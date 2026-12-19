// The camera effect that sets the bloom inside a volume, by the weight of the effect at the camera. The defaults hold
// outside the volumes: the initializers below, which PostProcessing/Renderer.cs reads from the material rows. They
// are the values of Bevy's Bloom::OLD_SCHOOL (bevy_post_process, v0.20.1).
module "PostProcessing/BloomEffect";
import PostProcessing.Effect.ICameraEffect;

// The twin of BloomEffect in BloomEffect.cs.
public struct BloomEffect : ICameraEffect
{
    // How much of the bloom the picture gets.
    public float intensity = 0.05;
    // How much more the wide, soft levels of the bloom count.
    public float lowFrequencyBoost = 0.7;
    // How the boost falls from the widest level to the narrowest, from 0 to less than 1.
    public float lowFrequencyBoostCurvature = 0.95;
    // The part of the levels that the bloom keeps, from the widest: 1 keeps them all.
    public float highPassFrequency = 1.0;
    // The light that a pixel must have to bloom, in the exposed picture.
    public float threshold = 0.6;
    // How soft the threshold is, from 0 to 1.
    public float thresholdSoftness = 0.2;
}
