using System.Runtime.CompilerServices;
using HomeManagement.Devices.Analytics.Reports.Rkllm;

namespace HomeManagement.Devices.Analytics.Tests;

/// <summary>
/// The structs must have the sizes and offsets of rkllm.h 1.3.1 on aarch64, or the runtime reads the wrong fields.
/// x64 has the same sizes and alignments for these types.
/// </summary>
public class RkllmNativeTests
{
    [Fact]
    public void Structs_HaveTheSizesOfTheRuntime()
    {
        Assert.Equal(120, Unsafe.SizeOf<RkllmExtendParam>());
        Assert.Equal(184, Unsafe.SizeOf<RkllmParam>());
        Assert.Equal(208, Unsafe.SizeOf<RkllmInput>());
        Assert.Equal(40, Unsafe.SizeOf<RkllmInferParam>());
        Assert.Equal(20, Unsafe.SizeOf<RkllmPerfStat>());
        Assert.Equal(72, Unsafe.SizeOf<RkllmResult>());
        Assert.Equal(48, Unsafe.SizeOf<RkllmCallback>());
    }

    [Fact]
    public void Param_FieldsAreAtTheOffsetsOfTheRuntime()
    {
        var param = default(RkllmParam);
        ref var start = ref Unsafe.As<RkllmParam, byte>(ref param);

        Assert.Equal(56, (int)Unsafe.ByteOffset(ref start, ref param.SkipSpecialToken));
        Assert.Equal(57, (int)Unsafe.ByteOffset(ref start, ref param.IgnoreEosToken));
        Assert.Equal(58, (int)Unsafe.ByteOffset(ref start, ref param.IsAsync));
        Assert.Equal(60, (int)Unsafe.ByteOffset(ref start, ref Unsafe.As<RkllmExtendParam, byte>(ref param.ExtendParam)));
        Assert.Equal(64, (int)Unsafe.ByteOffset(ref start, ref Unsafe.As<sbyte, byte>(ref param.ExtendParam.EmbedFlash)));
    }

    [Fact]
    public void Input_PromptIsAtTheStartOfTheUnion()
    {
        var input = default(RkllmInput);
        ref var start = ref Unsafe.As<RkllmInput, byte>(ref input);

        Assert.Equal(12, (int)Unsafe.ByteOffset(ref start, ref Unsafe.As<RkllmInputType, byte>(ref input.InputType)));
        Assert.Equal(16, (int)Unsafe.ByteOffset(ref start, ref Unsafe.As<nint, byte>(ref input.PromptInput)));
    }

    [Fact]
    public void InferParam_FieldsAreAtTheOffsetsOfTheRuntime()
    {
        var param = default(RkllmInferParam);
        ref var start = ref Unsafe.As<RkllmInferParam, byte>(ref param);

        Assert.Equal(24, (int)Unsafe.ByteOffset(ref start, ref Unsafe.As<nint, byte>(ref param.SamplingParams)));
        Assert.Equal(32, (int)Unsafe.ByteOffset(ref start, ref Unsafe.As<int, byte>(ref param.KeepHistory)));
        Assert.Equal(36, (int)Unsafe.ByteOffset(ref start, ref Unsafe.As<int, byte>(ref param.MaxNewTokens)));
    }

    [Fact]
    public void Callback_UserdataFollowsTheResultCallback()
    {
        var callback = default(RkllmCallback);
        ref var start = ref Unsafe.As<RkllmCallback, byte>(ref callback);

        Assert.Equal(8, (int)Unsafe.ByteOffset(ref start, ref Unsafe.As<nint, byte>(ref callback.ResultUserdata)));
    }
}
