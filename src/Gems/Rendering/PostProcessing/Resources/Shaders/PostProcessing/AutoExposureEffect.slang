// The camera effect that sets the eye's adaptation inside a volume, by the weight of the effect at the camera. The
// defaults hold outside the volumes. PostProcessing/Renderer.cs keeps a copy of them in _eye: change both. A volume
// with minEv equal to maxEv holds the exposure at one value.
module "PostProcessing/AutoExposureEffect";
import Effect.ICameraEffect;

// The twin of AutoExposureEffect in AutoExposureEffect.cs.
public struct AutoExposureEffect : ICameraEffect
{
    // The lowest and the highest light that the eye meters, in stops of the exposed light.
    public float minEv = -8.0;
    public float maxEv = 8.0;
    // The parts of the histogram, from its dark end, between which the eye meters: 0 to 1.
    public float filterLow = 0.1;
    public float filterHigh = 0.9;
    // How fast the eye adapts to more light and to less light, in stops for each second.
    public float speedBrighten = 3.0;
    public float speedDarken = 1.0;
    // The stops from the target under which the eye slows down.
    public float transitionDistance = 1.5;
}
