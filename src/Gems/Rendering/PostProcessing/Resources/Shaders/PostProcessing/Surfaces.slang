// The point effects of the volumes at each surface of a view, written into the images that the shading reads: the sky
// occlusion effect into the renderer's EnvironmentVisibility, and Core's Ambiance components into its AmbientLight and
// AmbientFloor. The pass runs after the prepass and the resolve of the transparency's layers, in each frame in which
// the view sees one of the two.
module "PostProcessing/Surfaces";
import Core.Heap;
import Core.Pass;
import View.View;
import Effect.IPointEffect;
import DeferredRendering.DepthNormal;
import DeferredRendering.Layers;
import PostProcessing.SkyOcclusionEffect;

// The twin of GpuAmbiance in GpuAmbiance.cs: the values of one of Core's Ambiance components, as the params of its
// row. Ambiance.cs of Core tells what each one is, and gives the defaults: each row sets each value.
public struct GpuAmbiance : IPointEffect
{
    public float3 color = float3(1.0);
    public float luminance = 0.0;
    public float share = 0.0;
    public float floor = 0.0;
    public float ceiling = 0.0;
}

// The twin of SurfaceVolumesConstants in SurfaceVolumesConstants.cs.
public struct SurfaceVolumesConstants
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
    // The light that the brightest directional light gives the ground, in lux (GpuWorld.Illuminance).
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
        PointEffect<GpuAmbiance> effect = GetPointEffect<GpuAmbiance>(constants.ambiance_effects, world_position);
        GpuAmbiance ambiance = effect.value;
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

// What WriteSurfaceLayers writes at each layer of a pixel: the effects at the point of the surface.
extension SurfaceVolumesConstants : ISurfaceWriter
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
    SurfaceVolumesConstants constants = LoadConstants<SurfaceVolumesConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    WriteSurfaceLayers(constants, view, constants.depth, constants.layers, id.xy);
}
