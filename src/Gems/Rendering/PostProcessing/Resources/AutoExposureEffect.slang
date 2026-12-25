// The camera effect that sets the eye's adaptation inside a volume, by the weight of the effect at the camera. The
// defaults hold outside the volumes: the initializers below, which PostProcessing/Renderer.cs reads from the material
// rows; they are the values of Bevy's AutoExposure::default() (bevy_post_process, v0.20.1). A volume with minEv equal
// to maxEv holds the exposure at one value.
module "PostProcessing/AutoExposureEffect";
import PostProcessing.Effect.ICameraEffect;

// The twin of AutoExposureEffect in AutoExposureEffect.cs.
public struct AutoExposureEffect : ICameraEffect
{
    // The lowest and the highest light that the eye meters, in stops of the exposed light. With the camera at EV100
    // 9.7, -8 is about 3.9 nits: a darker scene meters as -8, so a room that only a fire lights stays dark.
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
