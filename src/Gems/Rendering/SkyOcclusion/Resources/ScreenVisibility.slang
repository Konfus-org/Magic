// The part of the sky that each solid surface of the view sees, at half the size of the view. The pass that writes
// the EnvironmentVisibility image reads it with a depth-aware filter (get_screen_sky_visibility in
// SkyOcclusion/Occlusion.slang) in place of a march for each pixel. The passes run each frame, after the prepass.
//
// The normal of the surface comes from the depths (DeferredRendering/DepthNormal.slang). The prepass keeps only the
// normal of the normal map, which can point along a wall and move the march past the wall's end.
module "SkyOcclusion/ScreenVisibility";
import Magic.Core.Heap;
import Magic.Core.Pass;
import Magic.View.View;
import DeferredRendering.DepthNormal;
import SkyOcclusion.Occlusion;
import DeferredRendering.Layers;
import Magic.World.World;
import DeferredRendering.GBuffer;

// The twin of ScreenVisibilityConstants in ScreenVisibilityConstants.cs.
public struct ScreenVisibilityConstants
{
    public ViewRef view;
    // The depth of the prepass.
    public TextureRef depth;
    // The constants of the sky's occlusion.
    public uint occlusion;
    // The half-size target: the part of the sky in red, and the depth along the view in green, 0 for none.
    public uint target;
    // The normal of the prepass, whose alpha holds the flags of DeferredRendering/GBuffer.slang: a porous surface and a
    // stand-in are not solid, so they do not read this pass: the full-size pass gives each the porous path.
    public TextureRef normal;
    // The constants of the transparency's layers (GBuffer.Layers in GBuffer.cs of DeferredRendering); 0 for none.
    public uint layers;
}

// Whether the earlier writes of the image leave the opaque surface of a pixel any of the sky's light.
bool is_sky_left(ImageRef image, uint2 pixel)
{
    float4 earlier = image.LoadEarlier(pixel, 0u);
    return earlier.r > 0.0 || earlier.g > 0.0;
}

[shader("compute")]
[numthreads(8, 8, 1)]
public void WriteScreenVisibility(uint3 id : SV_DispatchThreadID)
{
    ScreenVisibilityConstants constants = LoadConstants<ScreenVisibilityConstants>();
    // The pixel of the view that the texel stands for: the first of its 2 by 2.
    int2 pixel = int2(id.xy) * 2;
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    if (any(float2(pixel) >= view.viewport.zw))
        return;

    StorageRef target = { constants.target, 0u };
    float depth = constants.depth.Load(pixel, 0).r;
    // The sky has no surface, and a surface that does not read the pass needs no march.
    if (depth <= 0.0 || is_not_solid_normal_flag(constants.normal.Load(pixel, 0).a))
    {
        target.Store(id.xy, float4(0.0));
        return;
    }

    // Where the earlier writes of the image leave none of the sky's light, the surface needs no march. The header's
    // y, z and w are the image's table, slot and write.
    GpuConstants header = GetPassHeader();
    ImageRef image = { header.y, header.z, header.w, 0u };
    if (!is_sky_left(image, uint2(pixel)))
    {
        target.Store(id.xy, float4(0.0));
        return;
    }

    float3 center = get_world_position(view, pixel, depth);
    float view_z = view.depth_ndc_to_view_z(depth);
    SkyOcclusionConstants occlusion = LoadConstants<SkyOcclusionConstants>(constants.occlusion);
    float visibility = 1.0;
    float2 uv = (center.xz - occlusion.world_min) * occlusion.inverse_extent;
    if (all(uv >= 0.0) && all(uv <= 1.0))
    {
        float3 N = get_depth_normal(view, constants.depth, pixel, depth);

        visibility = get_sky_horizons(occlusion, center, N, uv);
    }

    target.Store(id.xy, float4(visibility, view_z, 0.0, 0.0));
}

// What WriteSurfaceLayers writes at each layer of a pixel: the part of the sky that the surface sees, in each channel
// of the image.
struct SkyVisibilityWriter : ISurfaceWriter
{
    ScreenVisibilityConstants constants;
    SkyOcclusionConstants occlusion;
    ImageRef image;

    // An opaque surface that the earlier writes leave none of the sky's light takes 0, so that a room pays no march.
    void StoreOpaque(GpuView view, uint2 pixel, float depth)
    {
        float visibility = 0.0;
        if (is_sky_left(image, pixel))
        {
            float3 world_position = get_world_position(view, int2(pixel), depth);
            // A stand-in is not solid in the depths, as the half-size pass has it: it takes the porous path of
            // get_sky_occlusion, as a porous surface does, with a normal from the world's geometry, not from the
            // depths or the prepass.
            float alpha = constants.normal.Load(pixel, 0).a;
            bool is_stand_in = is_stand_in_normal_flag(alpha);
            bool is_porous = is_stand_in || is_porous_normal_flag(alpha);
            float3 N = is_stand_in ? get_stand_in_normal()
                : get_depth_normal(view, constants.depth, int2(pixel), depth);
            visibility = get_sky_occlusion(occlusion, world_position, N, is_porous, float2(pixel) + 0.5,
                view.depth_ndc_to_view_z(depth));
        }

        image.Store(pixel, 0u, float4(visibility, visibility, visibility, 1.0));
    }

    // The sky takes 1.
    void StoreNone(uint2 pixel) { image.Store(pixel, 0u, float4(1.0)); }

    // A glass takes the sky's light through it too, so each layer marches whatever the earlier writes left.
    void StoreLayer(GpuView view, uint2 pixel, uint layer, float depth, float3 N, uint mesh_flags)
    {
        float3 world_position = get_world_position(view, int2(pixel), depth);
        float visibility = get_sky_occlusion(occlusion, world_position, N,
            (mesh_flags & MESH_FLAGS_POROUS_BIT) != 0u, float2(pixel) + 0.5,
            view.depth_ndc_to_view_z(depth));
        image.Store(pixel, layer, float4(visibility, visibility, visibility, 1.0));
    }
}

// The part of the sky that each surface of the view sees, in each channel of the image that the shading reads, where
// it multiplies into the earlier writes: layer 0 for the opaque surface of the pixel, the layers after it for the
// transparency's layers. The header's x is the constants, and y, z and w the image's table, slot and write.
[shader("compute")]
[numthreads(8, 8, 1)]
public void WriteSkyVisibility(uint3 id : SV_DispatchThreadID)
{
    ScreenVisibilityConstants constants = LoadConstants<ScreenVisibilityConstants>();
    GpuConstants header = GetPassHeader();
    SkyVisibilityWriter writer;
    writer.constants = constants;
    writer.occlusion = LoadConstants<SkyOcclusionConstants>(constants.occlusion);
    writer.image = { header.y, header.z, header.w, 0u };
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    WriteSurfaceLayers(writer, view, constants.depth, constants.layers, id.xy);
}
