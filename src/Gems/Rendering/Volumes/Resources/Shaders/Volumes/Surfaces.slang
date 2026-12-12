// The point effects of the volumes at each surface of a view, written into the images that the shading reads: the sky
// occlusion effect into Core's EnvironmentVisibility, and the ambiance effect into its AmbientLight and
// AmbientFloor. The pass runs each frame, after the prepass and the resolve of the transparency's layers.
module "Volumes/Surfaces";
import Core.Heap;
import Core.Pass;
import Scene.View;
import Effect.IPointEffect;
import Shading.DepthNormal;
import Shading.Layers;
import Volumes.SkyOcclusionEffect;
import Volumes.AmbianceEffect;

// The twin of SurfaceVolumesConstants in the gem's Renderer.cs.
public struct SurfaceVolumesConstants
{
    public ViewRef view;
    // The depth of the prepass.
    public TextureRef depth;
    // The pixels of the view.
    public uint width;
    public uint height;
    // The constants of the transparency's layers (TransparencyLayers in RenderRecords.cs of Core); 0 for none.
    public uint layers;
    // The rows of the volumes of each effect; a count of 0 for none.
    public PointEffectsRef sky_effects;
    public PointEffectsRef ambiance_effects;
    // The images that the pass writes; none for an effect that the view does not see.
    public ImageRef environment_visibility;
    public ImageRef ambient_light;
    public ImageRef ambient_floor;
    // The light that the brightest directional light gives the ground, in lux (GpuScene.WorldIlluminance).
    public float world_illuminance;
}

// Writes the effects of the volumes at a point into each image, at the layer of the pixel.
void store_point(SurfaceVolumesConstants constants, uint2 pixel, uint layer, float3 world_position)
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
        PointEffect<AmbianceEffect> effect = GetPointEffect<AmbianceEffect>(constants.ambiance_effects, world_position);
        AmbianceEffect ambiance = effect.value;
        float3 light = ambiance.color * ambiance.luminance;
        float floor = min(max(ambiance.share * constants.world_illuminance, ambiance.floor), ambiance.ceiling);
        constants.ambient_light.Store(pixel, layer, float4(light * effect.weight, 1.0 - effect.weight));
        constants.ambient_floor.Store(pixel, layer, float4(ambiance.color * floor, effect.weight));
    }
}

// Writes the images where no surface is: each one as no volume changes it.
void store_none(SurfaceVolumesConstants constants, uint2 pixel)
{
    if (constants.environment_visibility.table != 0u)
        constants.environment_visibility.Store(pixel, 0u, float4(1.0));

    if (constants.ambient_light.table != 0u)
    {
        constants.ambient_light.Store(pixel, 0u, float4(0.0, 0.0, 0.0, 1.0));
        constants.ambient_floor.Store(pixel, 0u, float4(0.0));
    }
}

// The effects at each surface of the view: layer 0 for the opaque surface of the pixel, the layers after it for the
// transparency's layers. The header's x is the constants.
[shader("compute")]
[numthreads(8, 8, 1)]
public void cs_surface_volumes(uint3 id : SV_DispatchThreadID)
{
    SurfaceVolumesConstants constants = LoadConstants<SurfaceVolumesConstants>();
    uint2 pixel = id.xy;
    if (pixel.x >= constants.width || pixel.y >= constants.height)
        return;

    GpuView view = LoadConstants<GpuView>(constants.view.id);
    float depth = constants.depth.Load(int2(pixel), 0).r;
    if (depth > 0.0)
        store_point(constants, pixel, 0u, get_world_position(view, int2(pixel), depth));
    else
        store_none(constants, pixel);

    for (uint layer = 0u; layer < LAYER_COUNT; layer++)
    {
        float layer_depth;
        float3 N;
        uint mesh_flags;
        if (!LoadLayerPoint(constants.layers, pixel, layer, layer_depth, N, mesh_flags))
            continue;

        store_point(constants, pixel, layer + 1u, get_world_position(view, int2(pixel), layer_depth));
    }
}
