using System.Runtime.InteropServices;

namespace HomeManagement.Devices.Analytics.Reports.Rkllm;

// The C API of the RKLLM runtime 1.3.1, librkllmrt.so from https://github.com/airockchip/rknn-llm/tree/release-v1.3.1,
// rkllm-runtime/Linux/librkllm_api/include/rkllm.h. The layouts are those of aarch64; other runtime versions differ,
// e.g. 1.2.x has no ignore_eos_token, a smaller input union and a plain callback in rkllm_init.

internal enum RkllmCallState
{
    Normal = 0,
    Waiting = 1,
    Finish = 2,
    Error = 3
}

internal enum RkllmInputType
{
    Prompt = 0
}

internal enum RkllmInferMode
{
    Generate = 0
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct RkllmExtendParam
{
    public int BaseDomainId;
    public sbyte EmbedFlash;
    public sbyte EnabledCpusNum;
    public uint EnabledCpusMask;
    public byte NBatch;
    public sbyte UseCrossAttn;
    public fixed byte Reserved[104];
}

[StructLayout(LayoutKind.Sequential)]
internal struct RkllmParam
{
    public nint ModelPath;
    public int MaxContextLen;
    public int MaxNewTokens;
    public int TopK;
    public int NKeep;
    public float TopP;
    public float Temperature;
    public float RepeatPenalty;
    public float FrequencyPenalty;
    public float PresencePenalty;
    public int Mirostat;
    public float MirostatTau;
    public float MirostatEta;
    public byte SkipSpecialToken;
    public byte IgnoreEosToken;
    public byte IsAsync;
    public RkllmExtendParam ExtendParam;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct RkllmInput
{
    public nint Role;
    public byte EnableThinking;
    public RkllmInputType InputType;

    // The union of the inputs; a prompt only uses its first pointer. The largest member, the multimodal input
    // with its image, video and audio parts, has 192 bytes.
    public nint PromptInput;
    public fixed byte UnionRest[184];
}

[StructLayout(LayoutKind.Sequential)]
internal struct RkllmInferParam
{
    public RkllmInferMode Mode;
    public nint LoraParams;
    public nint PromptCacheParams;

    // Overrides the sampling of RkllmParam for one run when set.
    public nint SamplingParams;
    public int KeepHistory;

    // Replaces RkllmParam.MaxNewTokens for one run when above 0.
    public int MaxNewTokens;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RkllmPerfStat
{
    public float PrefillTimeMs;
    public int PrefillTokens;
    public float GenerateTimeMs;
    public int GenerateTokens;
    public float MemoryUsageMb;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RkllmResult
{
    public nint Text;
    public int TokenId;
    public nint LastHiddenLayerStates;
    public int LastHiddenLayerEmbdSize;
    public int LastHiddenLayerNumTokens;
    public nint Logits;
    public int LogitsVocabSize;
    public int LogitsNumTokens;
    public RkllmPerfStat Perf;
}

/// <summary>
/// The callbacks of rkllm_init. Only the result callback is needed: the model has its own tokenizer and embeddings.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct RkllmCallback
{
    public delegate* unmanaged[Cdecl]<RkllmResult*, nint, RkllmCallState, int> ResultCallback;
    public nint ResultUserdata;
    public nint TokenizerCallback;
    public nint TokenizerUserdata;
    public nint EmbedCallback;
    public nint EmbedUserdata;
}

/// <summary>
/// The functions of librkllmrt.so, loaded from a path rather than by name, so the runtime does not have to be installed system-wide.
/// </summary>
internal sealed unsafe class RkllmLibrary
{
    private RkllmLibrary(nint library)
    {
        CreateDefaultParam = (delegate* unmanaged[Cdecl]<RkllmParam>)NativeLibrary.GetExport(library, "rkllm_createDefaultParam");
        Init = (delegate* unmanaged[Cdecl]<nint*, RkllmParam*, RkllmCallback*, int>)NativeLibrary.GetExport(library, "rkllm_init");
        Run = (delegate* unmanaged[Cdecl]<nint, RkllmInput*, RkllmInferParam*, nint, int>)NativeLibrary.GetExport(library, "rkllm_run");
        Abort = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(library, "rkllm_abort");
        Destroy = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(library, "rkllm_destroy");
    }

    public delegate* unmanaged[Cdecl]<RkllmParam> CreateDefaultParam { get; }

    public delegate* unmanaged[Cdecl]<nint*, RkllmParam*, RkllmCallback*, int> Init { get; }

    public delegate* unmanaged[Cdecl]<nint, RkllmInput*, RkllmInferParam*, nint, int> Run { get; }

    public delegate* unmanaged[Cdecl]<nint, int> Abort { get; }

    public delegate* unmanaged[Cdecl]<nint, int> Destroy { get; }

    /// <summary>
    /// Loads the runtime once; it stays loaded, because unloading a library with NPU threads is not safe.
    /// </summary>
    public static RkllmLibrary Load(string path) => new(NativeLibrary.Load(path));
}
