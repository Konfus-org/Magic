// The point effect that scales the sky's light inside a volume, on top of what the sky's occlusion gives. Use it where
// the sky's occlusion leaks, such as the inside of a building.
module "ForwardRendering/SkyOcclusionEffect";
import Effect.IPointEffect;
import ForwardRendering.View;

public struct SkyOcclusionEffect : IPointEffect
{
    // The part of the sky's diffuse light that reaches a point inside, from 0 to 1.
    public float diffuse = 1.0;
    // The part of the sky's specular light, its reflection, that reaches a point inside, from 0 to 1.
    public float specular = 1.0;
}

// The parts of the sky's diffuse and specular light at a point, and how much of the effect holds there.
public struct SkyVolumeLight
{
    public float diffuse;
    public float specular;
    public float weight;
}

// The sky's light at a point after the view's volumes.
public SkyVolumeLight get_sky_volumes(GpuView view, float3 world_position)
{
    PointEffect<SkyOcclusionEffect> effect =
        GetPointEffect<SkyOcclusionEffect>(view.sky_occlusion_effects, world_position);
    SkyVolumeLight light;
    light.diffuse = lerp(1.0, saturate(effect.value.diffuse), effect.weight);
    light.specular = lerp(1.0, saturate(effect.value.specular), effect.weight);
    light.weight = effect.weight;
    return light;
}
