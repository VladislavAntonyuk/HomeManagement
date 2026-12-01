using System.Runtime.InteropServices;

namespace HomeManagement.Devices.Analytics.Reports.Rkllm;

// The C API of the RKLLM runtime 1.2.3, librkllmrt.so from https://github.com/airockchip/rknn-llm/tree/release-v1.2.3,
// rkllm-runtime/Linux/librkllm_api/include/rkllm.h. The layouts are those of aarch64; other runtime versions differ.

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
    public byte IsAsync;
    public nint ImgStart;
    public nint ImgEnd;
    public nint ImgContent;
    public RkllmExtendParam ExtendParam;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct RkllmInput
{
    public nint Role;
    public byte EnableThinking;
    public RkllmInputType InputType;

    // The union of the inputs; a prompt only uses its first pointer. The largest member, the multimodal input, has 48 bytes.
    public nint PromptInput;
    public fixed byte UnionRest[40];
}

[StructLayout(LayoutKind.Sequential)]
internal struct RkllmInferParam
{
    public RkllmInferMode Mode;
    public nint LoraParams;
    public nint PromptCacheParams;
    public int KeepHistory;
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
/// The functions of librkllmrt.so, loaded from a path rather than by name, so the runtime does not have to be installed system-wide.
/// </summary>
internal sealed unsafe class RkllmLibrary
{
    private RkllmLibrary(nint library)
    {
        CreateDefaultParam = (delegate* unmanaged[Cdecl]<RkllmParam>)NativeLibrary.GetExport(library, "rkllm_createDefaultParam");
        Init = (delegate* unmanaged[Cdecl]<nint*, RkllmParam*, delegate* unmanaged[Cdecl]<RkllmResult*, nint, RkllmCallState, int>, int>)NativeLibrary.GetExport(library, "rkllm_init");
        Run = (delegate* unmanaged[Cdecl]<nint, RkllmInput*, RkllmInferParam*, nint, int>)NativeLibrary.GetExport(library, "rkllm_run");
        Abort = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(library, "rkllm_abort");
        Destroy = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(library, "rkllm_destroy");
    }

    public delegate* unmanaged[Cdecl]<RkllmParam> CreateDefaultParam { get; }

    public delegate* unmanaged[Cdecl]<nint*, RkllmParam*, delegate* unmanaged[Cdecl]<RkllmResult*, nint, RkllmCallState, int>, int> Init { get; }

    public delegate* unmanaged[Cdecl]<nint, RkllmInput*, RkllmInferParam*, nint, int> Run { get; }

    public delegate* unmanaged[Cdecl]<nint, int> Abort { get; }

    public delegate* unmanaged[Cdecl]<nint, int> Destroy { get; }

    /// <summary>
    /// Loads the runtime once; it stays loaded, because unloading a library with NPU threads is not safe.
    /// </summary>
    public static RkllmLibrary Load(string path) => new(NativeLibrary.Load(path));
}
