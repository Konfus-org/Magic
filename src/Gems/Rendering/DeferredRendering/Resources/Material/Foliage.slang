// Foliage: leaves and needles. A leaf is not a metal and gives no light of its own, so the material has no metalness
// and no emissive colour: a base colour and a roughness, each a factor that a map multiplies where the material names
// one, and a normal map. It declares itself porous: light goes through the gaps between its leaves, so a gem that
// finds what covers a point does not take the whole tree as a solid.
module "DeferredRendering/Material/Foliage";

import Magic.Core.Heap;
import Magic.Surface.Surface;
import Magic.Material.IMaterial;

public struct Foliage : IMaterial
{
    public static const uint Porous = 1;

    public float4 color;
    public float roughness;
    // The colour map and the sampler it is read with. An id of 0 means none.
    public TextureRef colorMap;
    public SamplerRef colorMapSampler;
    // The tangent-space normal map and the sampler it is read with, as the standard material has it. An id of 0 means
    // none.
    public TextureRef normalMap;
    public SamplerRef normalMapSampler;
    // The occlusion-roughness-metalness map and the sampler it is read with, as glTF packs it. An id of 0 means none.
    // Its occlusion and its roughness are read. Its metalness is not.
    public TextureRef ormMap;
    public SamplerRef ormMapSampler;

    public SurfaceOutputs Evaluate(SurfaceInputs inputs)
    {
        float4 base = color * inputs.SampleFactor(colorMap, colorMapSampler);

        float2 occlusionRoughness = inputs.SampleFactor(ormMap, ormMapSampler).rg;

        SurfaceOutputs surface;
        surface.baseColor = base.rgb;
        surface.alpha = base.a;
        surface.normal = inputs.SampleNormal(normalMap, normalMapSampler);
        surface.roughness = roughness * occlusionRoughness.g;
        surface.metalness = 0.0;
        surface.emissive = float3(0.0);
        surface.occlusion = occlusionRoughness.r;
        return surface;
    }
}
