using System.Runtime.InteropServices;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>AutoExposureEffect</c> in <c>PostProcessing/AutoExposureEffect.slang</c>: the values of the eye's
/// adaptation that a volume sets.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct AutoExposureEffect
{
    public float MinEv;
    public float MaxEv;
    public float FilterLow;
    public float FilterHigh;
    public float SpeedBrighten;
    public float SpeedDarken;
    public float TransitionDistance;
}
