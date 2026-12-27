using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>AutoExposureConstants</c> in <c>PostProcessing/AutoExposure.slang</c>: Bevy's
/// <c>AutoExposureUniform</c> and <c>AutoExposureCompensationCurveUniform</c>, and the resources of the two passes.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct AutoExposureConstants
{
    public GpuTexture Source;
    public GpuTexture Compensation;
    public GpuBuffer Histogram;
    public GpuBuffer Exposure;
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
    public float DeltaTimeSec;
}
