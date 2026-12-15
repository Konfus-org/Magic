using System.Runtime.InteropServices;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>BloomEffect</c> in <c>PostProcessing/BloomEffect.slang</c>: the bloom's values that a volume sets.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BloomEffect
{
    public float Intensity;
    public float LowFrequencyBoost;
    public float LowFrequencyBoostCurvature;
    public float HighPassFrequency;
    public float Threshold;
    public float ThresholdSoftness;
}
