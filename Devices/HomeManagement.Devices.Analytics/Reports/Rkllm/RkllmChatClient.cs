using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace HomeManagement.Devices.Analytics.Reports.Rkllm;

/// <summary>
/// Runs an RKLLM model on the RK3588 NPU in this process, through librkllmrt.so.
/// The model is loaded for one answer and released right after it, so its memory is used for a few minutes a day only;
/// the board has 4 GB, most of which Frigate and the hub need.
/// </summary>
public sealed class RkllmChatClient(IOptions<LlmOptions> options, DataFolder dataFolder, ILogger<RkllmChatClient> logger) : IChatClient
{
    /// <summary>
    /// Written before the model runs and deleted after it, so a crash in the native runtime, which ends the process,
    /// is not repeated after every restart of the service.
    /// </summary>
    private const string RunMarkerFileName = "rkllm-running";

    private readonly SemaphoreSlim _running = new(1, 1);
    private RkllmLibrary? _library;

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var modelPath = LlmOptions.ExpandHome(settings.ModelPath);
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException($"the model {modelPath} is missing; run llm/setup-llm.sh", modelPath);
        }

        var marker = Path.Combine(dataFolder.Path, RunMarkerFileName);
        if (File.Exists(marker))
        {
            var crashedAt = File.GetLastWriteTimeUtc(marker);
            File.Delete(marker);
            throw new InvalidOperationException($"the model stopped the service the last time it ran ({crashedAt:u}), so it is skipped once; see journalctl -u home-management-analytics");
        }

        EnsureEnoughMemory(modelPath, settings.MemoryReserveMb);

        // The NPU runs one model at a time.
        await _running.WaitAsync(cancellationToken);
        try
        {
            var library = _library ??= RkllmLibrary.Load(LlmOptions.ExpandHome(settings.RuntimeLibrary));

            // One user turn: the chat template stored in the model adds the special tokens.
            var prompt = string.Join(Environment.NewLine + Environment.NewLine, messages.Select(x => x.Text).Where(x => !string.IsNullOrWhiteSpace(x)));

            RunState run;
            await File.WriteAllTextAsync(marker, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), cancellationToken);
            try
            {
                run = await Task.Factory.StartNew(
                    () => Generate(library, modelPath, prompt, settings, chatOptions, cancellationToken),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
            }
            finally
            {
                // The process is alive, so the runtime did not crash it.
                File.Delete(marker);
            }

            cancellationToken.ThrowIfCancellationRequested();
            logger.LogInformation(
                "RKLLM: prefill of {PrefillTokens} tokens in {PrefillMs:0} ms, {GenerateTokens} tokens generated in {GenerateMs:0} ms, {MemoryMb:0} MB.",
                run.Perf.PrefillTokens,
                run.Perf.PrefillTimeMs,
                run.Perf.GenerateTokens,
                run.Perf.GenerateTimeMs,
                run.Perf.MemoryUsageMb);

            // The runtime does not tell why it stopped. It may not count the first token, which the prefill gives.
            var maxTokens = chatOptions?.MaxOutputTokens ?? settings.MaxOutputTokens;
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, run.Text.ToString()))
            {
                FinishReason = run.Perf.GenerateTokens >= maxTokens - 1 ? ChatFinishReason.Length : ChatFinishReason.Stop,
                Usage = new UsageDetails { InputTokenCount = run.Perf.PrefillTokens, OutputTokenCount = run.Perf.GenerateTokens }
            };
        }
        finally
        {
            _running.Release();
        }
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The report needs the whole answer.");

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() => _running.Dispose();

    /// <summary>
    /// The model takes about as much memory as its file. Without that much, loading it would make the kernel kill a process, maybe Frigate.
    /// Swap counts, because the kernel can move idle pages of other processes there; the model itself is never swapped.
    /// </summary>
    private static void EnsureEnoughMemory(string modelPath, int reserveMb)
    {
        if (ReadMemInfo() is not { } memory)
        {
            return;
        }

        var neededMb = new FileInfo(modelPath).Length / (1024 * 1024) + reserveMb;
        var availableMb = (memory.AvailableKb + memory.SwapFreeKb) / 1024;
        if (availableMb < neededMb)
        {
            throw new InsufficientMemoryException($"not enough memory for the model: {availableMb} MB free with swap, {neededMb} MB needed");
        }
    }

    private static (long AvailableKb, long SwapFreeKb)? ReadMemInfo()
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        // Lines like "MemAvailable:    2412345 kB".
        var values = File.ReadAllLines("/proc/meminfo")
            .Select(x => x.Split(':', 2))
            .Where(x => x.Length == 2)
            .ToDictionary(x => x[0], x => long.TryParse(x[1].Trim().Split(' ')[0], CultureInfo.InvariantCulture, out var kb) ? kb : 0);
        return (values.GetValueOrDefault("MemAvailable"), values.GetValueOrDefault("SwapFree"));
    }

    private static unsafe RunState Generate(RkllmLibrary library, string modelPath, string prompt, LlmOptions settings, ChatOptions? chatOptions, CancellationToken token)
    {
        var state = new RunState();
        var stateHandle = GCHandle.Alloc(state);
        var modelPathUtf8 = Marshal.StringToCoTaskMemUTF8(modelPath);
        var roleUtf8 = Marshal.StringToCoTaskMemUTF8("user");
        var promptUtf8 = Marshal.StringToCoTaskMemUTF8(prompt);
        nint handle = 0;
        try
        {
            var param = library.CreateDefaultParam();
            param.ModelPath = modelPathUtf8;
            param.MaxContextLen = settings.MaxContextLength;
            param.MaxNewTokens = chatOptions?.MaxOutputTokens ?? settings.MaxOutputTokens;
            param.Temperature = chatOptions?.Temperature ?? settings.Temperature;
            param.TopK = chatOptions?.TopK ?? settings.TopK;
            param.TopP = chatOptions?.TopP ?? settings.TopP;
            param.RepeatPenalty = settings.RepeatPenalty;
            param.PresencePenalty = chatOptions?.PresencePenalty ?? settings.PresencePenalty;
            param.FrequencyPenalty = chatOptions?.FrequencyPenalty ?? settings.FrequencyPenalty;
            param.SkipSpecialToken = 1;
            param.IsAsync = 0;
            // Reads the token embeddings from the model file instead of keeping them in memory.
            param.ExtendParam.EmbedFlash = (sbyte)(settings.EmbedFlash ? 1 : 0);

            // The demo of the runtime passes no userdata to rkllm_run, so the state is given both here and to the run.
            var callback = new RkllmCallback { ResultCallback = &OnResult, ResultUserdata = GCHandle.ToIntPtr(stateHandle) };
            var status = library.Init(&handle, &param, &callback);
            if (status != 0 || handle == 0)
            {
                throw new InvalidOperationException($"rkllm_init returned {status} for {modelPath}; the model may need another RKLLM runtime version");
            }

            var input = new RkllmInput
            {
                Role = roleUtf8,
                EnableThinking = 0,
                InputType = RkllmInputType.Prompt,
                PromptInput = promptUtf8
            };
            var inferParam = new RkllmInferParam { Mode = RkllmInferMode.Generate, KeepHistory = 0 };

            var runningHandle = handle;
            using (token.Register(() => library.Abort(runningHandle)))
            {
                status = library.Run(handle, &input, &inferParam, GCHandle.ToIntPtr(stateHandle));
            }

            if (status != 0 || state.Failed)
            {
                throw new InvalidOperationException($"rkllm_run returned {status}");
            }

            return state;
        }
        finally
        {
            if (handle != 0)
            {
                // Releases the model and its NPU memory.
                library.Destroy(handle);
            }

            Marshal.FreeCoTaskMem(promptUtf8);
            Marshal.FreeCoTaskMem(roleUtf8);
            Marshal.FreeCoTaskMem(modelPathUtf8);
            stateHandle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int OnResult(RkllmResult* result, nint userdata, RkllmCallState callState)
    {
        if (userdata == 0 || GCHandle.FromIntPtr(userdata).Target is not RunState state)
        {
            return 0;
        }

        try
        {
            switch (callState)
            {
                // While waiting, the runtime holds back the bytes of an incomplete UTF-8 character.
                case RkllmCallState.Normal when result is not null && result->Text != 0:
                    state.Text.Append(Marshal.PtrToStringUTF8(result->Text));
                    break;
                case RkllmCallState.Finish when result is not null:
                    state.Perf = result->Perf;
                    break;
                case RkllmCallState.Error:
                    state.Failed = true;
                    break;
            }
        }
        catch
        {
            // An exception must not cross into native code.
            state.Failed = true;
        }

        return 0;
    }

    private sealed class RunState
    {
        public StringBuilder Text { get; } = new();

        public RkllmPerfStat Perf { get; set; }

        public bool Failed { get; set; }
    }
}
