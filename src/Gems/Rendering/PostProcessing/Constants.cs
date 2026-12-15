using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>AutoExposureConstants</c> in <c>PostProcessing/AutoExposure.slang</c>: Bevy's
/// <c>AutoExposureUniform</c> and <c>AutoExposureCompensationCurveUniform</c>, and the resources of the two passes.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct AutoExposureConstants
{
    public uint Color;
    public uint Compensation;
    public uint Histogram;
    public uint Exposure;
    public float MinLogLum;
    public float InvLogLumRange;
    public float LogLumRange;
    public float LowPercent;
    public float HighPercent;
    public float SpeedUp;
    public float SpeedDown;
    public float ExponentialTransitionDistance;
    public float CurveMinLogLum;
    public float CurveInvLogLumRange;
    public float MinCompensation;
    public float CompensationRange;
    public float DeltaTime;
}

/// <summary>
/// The twin of <c>BloomConstants</c> in <c>PostProcessing/Bloom.slang</c>: Bevy's <c>BloomUniforms</c> for a bloom over
/// the whole picture, and the textures.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BloomConstants
{
    public uint Source;
    public uint Bloom;
    public uint Sampler;
    public Vector4 ThresholdPrecomputations;

    /// <summary>
    /// The auto exposure's buffer: one float, the view's exposure in stops.
    /// </summary>
    public uint Exposure;
}

/// <summary>
/// The twin of <c>PixelEffectConstants</c> in <c>PostProcessing/PixelEffect.slang</c>: the row of one pixel effect
/// pass.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct PixelEffectConstants
{
    public uint Source;
    public uint Sampler;
    public uint Destination;
    public uint Params;
    public uint ParamsOffset;
    public float Weight;
}

/// <summary>
/// The twin of <c>TonemappingConstants</c> in <c>PostProcessing/Tonemapping.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct TonemappingConstants
{
    public uint Source;
    public uint Sampler;
    public uint Bloom;
    public uint Exposure;
    public uint Lut;
    public uint Display;
    public float BloomConstant;
    public Vector3 Black;
}
