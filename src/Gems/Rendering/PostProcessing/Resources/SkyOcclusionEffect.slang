// The point effect that scales the sky's light inside a volume. Use it where the sky's light leaks, such as the inside
// of a building.
module "PostProcessing/SkyOcclusionEffect";
import PostProcessing.Effect.IPointEffect;

public struct SkyOcclusionEffect : IPointEffect
{
    // The part of the sky's diffuse light that reaches a point inside, from 0 to 1.
    public float diffuse = 1.0;
    // The part of the sky's specular light, its reflection, that reaches a point inside, from 0 to 1.
    public float specular = 1.0;
}
