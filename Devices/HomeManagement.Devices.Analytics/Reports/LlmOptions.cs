namespace HomeManagement.Devices.Analytics.Reports;

public enum LlmProvider
{
    /// <summary>
    /// An RKLLM model on the NPU of a Rockchip board, run in this process.
    /// </summary>
    Rkllm,

    /// <summary>
    /// A server with an OpenAI-compatible API, e.g. Ollama or LM Studio on a PC.
    /// </summary>
    OpenAI
}

/// <summary>
/// The local language model that writes the analysis.
/// </summary>
public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    /// <summary>
    /// When false, or when the model does not answer, the report has the facts only.
    /// </summary>
    public bool Enabled { get; set; } = true;

    public LlmProvider Provider { get; set; } = LlmProvider.Rkllm;

    /// <summary>
    /// The .rkllm model for <see cref="LlmProvider.Rkllm"/>. ~ is the home folder; setup-llm.sh links the downloaded model here.
    /// </summary>
    public string ModelPath { get; set; } = "~/rkllm/model.rkllm";

    /// <summary>
    /// The RKLLM runtime 1.3.1 for <see cref="LlmProvider.Rkllm"/>; setup-llm.sh downloads it.
    /// </summary>
    public string RuntimeLibrary { get; set; } = "~/rkllm/librkllmrt.so";

    /// <summary>
    /// Tokens of the prompt and the answer together. The prompt and the key facts take about 1100, all the facts up to about 2000, the answer up to <see cref="MaxOutputTokens"/>.
    /// </summary>
    public int MaxContextLength { get; set; } = 4096;

    /// <summary>
    /// Memory left for the rest of the board while the model is loaded. The model is not loaded when there is less.
    /// </summary>
    public int MemoryReserveMb { get; set; } = 300;

    /// <summary>
    /// Reads the token embeddings from the model file instead of memory, which saves a few hundred megabytes.
    /// </summary>
    public bool EmbedFlash { get; set; } = true;

    /// <summary>
    /// Base address of the OpenAI-compatible API, ending with /v1, for <see cref="LlmProvider.OpenAI"/>.
    /// </summary>
    public string Endpoint { get; set; } = "http://localhost:11434/v1";

    /// <summary>
    /// The model name for <see cref="LlmProvider.OpenAI"/>.
    /// </summary>
    public string Model { get; set; } = "qwen3:1.7b";

    /// <summary>
    /// Local servers ignore the key, but the client needs one.
    /// </summary>
    public string ApiKey { get; set; } = "local";

    /// <summary>
    /// The NPU writes a few tokens a second and has to load the model first.
    /// </summary>
    public int TimeoutMinutes { get; set; } = 15;

    /// <summary>
    /// The longest answer. English takes about 4.5 characters a token, so 800 tokens stay within the 4096 characters of a Telegram message with its title.
    /// A report is much shorter; an answer that reaches the limit is a loop and never becomes a report.
    /// </summary>
    public int MaxOutputTokens { get; set; } = 800;

    // The sampling below was chosen for Qwen3.5-0.8B by comparing reports of several days, see the ReadMe.

    /// <summary>
    /// Has no effect while <see cref="TopK"/> is 1; a temperature of 0 is avoided because the runtimes may not handle it.
    /// </summary>
    public float Temperature { get; set; } = 0.3f;

    /// <summary>
    /// 1 always takes the most likely token: the model copies the numbers of the facts most faithfully and attaches them to the right device.
    /// </summary>
    public int TopK { get; set; } = 1;

    public float TopP { get; set; } = 1f;

    /// <summary>
    /// Makes the model avoid every recent token, also the ones of the facts it should copy, so 1 (off) by default.
    /// </summary>
    public float RepeatPenalty { get; set; } = 1f;

    /// <summary>
    /// Makes the model avoid tokens it already wrote, which keeps it from repeating a sentence until the output limit.
    /// From 1 up it also avoids the numbers it should copy and invents others.
    /// </summary>
    public float PresencePenalty { get; set; } = 0.5f;

    public float FrequencyPenalty { get; set; }

    /// <summary>
    /// The <see cref="FrequencyPenalty"/> of the second attempt, after an answer that did not end within <see cref="MaxOutputTokens"/>.
    /// It grows with every repetition, so it can end a loop that <see cref="PresencePenalty"/> cannot: that one is the same for every token already written.
    /// It also grows for the digits of the numbers to copy, so it is not used for the first attempt.
    /// </summary>
    public float RetryFrequencyPenalty { get; set; } = 0.3f;

    /// <summary>
    /// Appended to the prompt, e.g. /no_think for a Qwen3 model. Qwen3.5 has no such switch; the runtime turns its thinking off.
    /// </summary>
    public string PromptSuffix { get; set; } = string.Empty;

    /// <summary>
    /// What the model should know about the home, e.g. "Bluetti is a solar battery; the boiler heats water."
    /// </summary>
    public string? HomeDescription { get; set; }

    public static string ExpandHome(string path)
        => path.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..])
            : path;
}
