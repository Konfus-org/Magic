// The point effects of the volumes at each surface of a view, written into the images that the shading reads: the sky
// occlusion effect into the renderer's EnvironmentVisibility, and Core's Ambiance components that have a Volume into
// its AmbientLight and AmbientFloor. The pass runs after the prepass and the resolve of the transparency's layers, in
// each frame in which the view sees one of the two.
module "PostProcessing/Surfaces";
import Magic.Core.Heap;
import Magic.Core.Pass;
import Magic.View.View;
import PostProcessing.Effect.IPointEffect;
import DeferredRendering.DepthNormal;
import DeferredRendering.Layers;
import DeferredRendering.Lights;
import PostProcessing.SkyOcclusionEffect;

// An ambiance of a volume as a point effect: its values are the params of its row, and each row sets each value.
struct AmbianceEffect : IPointEffect
{
    GpuAmbiance ambiance = GpuAmbiance();
}

// The twin of WriteSurfaceVolumesConstants in WriteSurfaceVolumesConstants.cs.
public struct WriteSurfaceVolumesConstants
{
    public ViewRef view;
    // The depth of the prepass.
    public TextureRef depth;
    // The constants of the transparency's layers (GBuffer.Layers in GBuffer.cs of DeferredRendering); 0 for none.
    public uint layers;
    // The rows of the volumes of the sky occlusion effect and of the ambiances; a count of 0 for none.
    public GpuPointEffects sky_effects;
    public GpuPointEffects ambiance_effects;
    // The images that the pass writes; none for an effect that the view does not see.
    public ImageRef environment_visibility;
    public ImageRef ambient_light;
    public ImageRef ambient_floor;
    // The world's ambiance, under the volumes (GpuLights.ambiance).
    public GpuAmbiance world_ambiance;
    // The light that the brightest directional light gives the ground, in lux (GpuWorld.Illuminance).
    public float world_illuminance;
}

// a moved towards b by weight, from 0 to 1, value by value. Each is a * (1 - weight) + b * weight, not lerp: a ceiling
// with no top, float.MaxValue, then gives b's own ceiling at a weight of 1, where a + (b - a) * weight gives 0.
GpuAmbiance get_blended_ambiance(GpuAmbiance a, GpuAmbiance b, float weight)
{
    float rest = 1.0 - weight;
    GpuAmbiance blended;
    blended.color = a.color * rest + b.color * weight;
    blended.luminance = a.luminance * rest + b.luminance * weight;
    blended.share = a.share * rest + b.share * weight;
    blended.floor = a.floor * rest + b.floor * weight;
    blended.ceiling = a.ceiling * rest + b.ceiling * weight;
    return blended;
}

// Writes the effects of the volumes at a point into each image, at the layer of the pixel.
void store_point(WriteSurfaceVolumesConstants constants, uint2 pixel, uint layer, float3 world_position)
{
    if (constants.environment_visibility.table != 0u)
    {
        PointEffect<SkyOcclusionEffect> sky = GetPointEffect<SkyOcclusionEffect>(constants.sky_effects, world_position);
        float diffuse = lerp(1.0, saturate(sky.value.diffuse), sky.weight);
        float specular = lerp(1.0, saturate(sky.value.specular), sky.weight);
        constants.environment_visibility.Store(pixel, layer, float4(diffuse, specular, 1.0, 1.0));
    }

    if (constants.ambient_light.table != 0u)
    {
        // The world's ambiance under the volumes', whose values move it by their weight, as the layers of
        // GetPointEffect do. Where no volume holds, the images leave the world's ambiance to the shading.
        PointEffect<AmbianceEffect> effect = GetPointEffect<AmbianceEffect>(constants.ambiance_effects, world_position);
        float4 light = float4(0.0);
        float4 floor = float4(0.0);
        if (effect.weight > 0.0)
        {
            GpuAmbiance ambiance = get_blended_ambiance(constants.world_ambiance, effect.value.ambiance, effect.weight);
            light = float4(ambiance.GetLight(), 1.0);
            floor = float4(ambiance.GetFloor(constants.world_illuminance), 1.0);
        }

        constants.ambient_light.Store(pixel, layer, light);
        constants.ambient_floor.Store(pixel, layer, floor);
    }
}

// Writes the images where no surface is: each one as no volume changes it.
void store_none(WriteSurfaceVolumesConstants constants, uint2 pixel)
{
    if (constants.environment_visibility.table != 0u)
        constants.environment_visibility.Store(pixel, 0u, float4(1.0));

    if (constants.ambient_light.table != 0u)
    {
        constants.ambient_light.Store(pixel, 0u, float4(0.0));
        constants.ambient_floor.Store(pixel, 0u, float4(0.0));
    }
}

// What WriteSurfaceLayers writes at each layer of a pixel: the effects at the point of the surface.
extension WriteSurfaceVolumesConstants : ISurfaceWriter
{
    void StoreOpaque(GpuView view, uint2 pixel, float depth)
    {
        store_point(this, pixel, 0u, get_world_position(view, int2(pixel), depth));
    }

    void StoreNone(uint2 pixel) { store_none(this, pixel); }

    void StoreLayer(GpuView view, uint2 pixel, uint layer, float depth, float3 N, uint mesh_flags)
    {
        store_point(this, pixel, layer, get_world_position(view, int2(pixel), depth));
    }
}

// The effects at each surface of the view: layer 0 for the opaque surface of the pixel, the layers after it for the
// transparency's layers. The header's x is the constants.
[shader("compute")]
[numthreads(8, 8, 1)]
public void WriteSurfaceVolumes(uint3 id : SV_DispatchThreadID)
{
    WriteSurfaceVolumesConstants constants = LoadConstants<WriteSurfaceVolumesConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    WriteSurfaceLayers(constants, view, constants.depth, constants.layers, id.xy);
}
