using System.Runtime.InteropServices;

namespace Magic.PostEffects;

/// <summary>
/// The twin of <c>BloomEffect</c> in <c>PostEffects/BloomEffect.slang</c>: the bloom's values that a volume sets.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuBloomEffect
{
    public float Intensity;
    public float LowFrequencyBoost;
    public float LowFrequencyBoostCurvature;
    public float HighPassFrequency;
    public float Threshold;
    public float ThresholdSoftness;
}

/// <summary>
/// The twin of <c>AutoExposureEffect</c> in <c>PostEffects/AutoExposureEffect.slang</c>: the values of the eye's
/// adaptation that a volume sets.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuAutoExposureEffect
{
    public float MinEv;
    public float MaxEv;
    public float FilterLow;
    public float FilterHigh;
    public float SpeedBrighten;
    public float SpeedDarken;
    public float TransitionDistance;
}
