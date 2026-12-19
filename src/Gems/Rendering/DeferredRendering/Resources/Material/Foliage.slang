// Foliage: leaves and needles, shaded as the standard material is, with the same params. It declares itself porous:
// light goes through the gaps between its leaves, so a gem that finds what covers a point does not take the whole
// tree as a solid.
module "DeferredRendering/Material/Foliage";

import Magic.Core.Heap;
import Magic.Surface.Surface;
import Magic.Material.IMaterial;
import DeferredRendering.Material.Standard;

public struct Foliage : IMaterial
{
    public static const uint Porous = 1;

    public float4 color;
    public float roughness;
    public float metalness;
    public float3 emissive;
    // The maps of the standard material, and the samplers they are read with. An id of 0 means none.
    public TextureRef colorMap;
    public SamplerRef colorMapSampler;
    public TextureRef normalMap;
    public SamplerRef normalMapSampler;
    public TextureRef ormMap;
    public SamplerRef ormMapSampler;
    public TextureRef emissiveMap;
    public SamplerRef emissiveMapSampler;

    public SurfaceOutputs Evaluate(SurfaceInputs inputs)
    {
        Standard standard;
        standard.color = color;
        standard.roughness = roughness;
        standard.metalness = metalness;
        standard.emissive = emissive;
        standard.colorMap = colorMap;
        standard.colorMapSampler = colorMapSampler;
        standard.normalMap = normalMap;
        standard.normalMapSampler = normalMapSampler;
        standard.ormMap = ormMap;
        standard.ormMapSampler = ormMapSampler;
        standard.emissiveMap = emissiveMap;
        standard.emissiveMapSampler = emissiveMapSampler;
        return standard.Evaluate(inputs);
    }
}
