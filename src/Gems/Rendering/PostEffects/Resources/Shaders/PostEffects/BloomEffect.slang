// The camera effect that sets the bloom inside a volume. Each param takes the place of the setting of the same name
// in the post effects' settings (PostEffects.Bloom...), by the weight of the effect at the camera. The defaults are
// those of the settings.
module "PostEffects/BloomEffect";
import Effect.ICameraEffect;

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
