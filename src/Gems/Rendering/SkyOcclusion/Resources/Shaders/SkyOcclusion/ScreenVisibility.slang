// The part of the sky that each solid surface of the view sees, at half the size of the view. The pass that writes
// the EnvironmentVisibility image reads it with a depth-aware filter (get_screen_sky_visibility in SkyOcclusion/Occlusion.slang)
// in place of a march for each pixel. The passes run each frame, after the prepass.
//
// The normal of the surface comes from the depths (Shading/DepthNormal.slang). The prepass keeps only the
// normal of the normal map, which can point along a wall and move the march past the wall's end.
module "SkyOcclusion/ScreenVisibility";
import Core.Heap;
import Core.Pass;
import Scene.View;
import Shading.DepthNormal;
import SkyOcclusion.Occlusion;
import Shading.Layers;
import Scene.Scene;
import Shading.GBuffer;

// The twin of ScreenVisibilityConstants in the gem's Renderer.cs.
public struct ScreenVisibilityConstants
{
    public ViewRef view;
    // The depth of the prepass.
    public TextureRef depth;
    // The constants of the sky's occlusion.
    public uint occlusion;
    // The half-size target: the part of the sky in red, and the depth along the view in green, 0 for none.
    public uint target;
    // The pixels of the view.
    public uint width;
    public uint height;
    // The normals of the prepass, whose alpha holds the flags of Shading/GBuffer.slang: a porous surface and a
    // stand-in do not read this pass.
    public TextureRef normals;
    // The constants of the transparency's layers (TransparencyLayers in RenderRecords.cs of Core); 0 for none.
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
public void cs_screen_visibility(uint3 id : SV_DispatchThreadID)
{
    ScreenVisibilityConstants constants = LoadConstants<ScreenVisibilityConstants>();
    // The pixel of the view that the texel stands for: the first of its 2 by 2.
    int2 pixel = int2(id.xy) * 2;
    if (pixel.x >= int(constants.width) || pixel.y >= int(constants.height))
        return;

    StorageRef target = { constants.target, 0u };
    float depth = constants.depth.Load(pixel, 0).r;
    // The sky has no surface, and a surface that does not read the pass needs no march.
    if (depth <= 0.0 || is_not_solid_normal_flag(constants.normals.Load(pixel, 0).a))
    {
        target.Store(id.xy, float4(0.0));
        return;
    }

    // Where the earlier writes of the image leave none of the sky's light, the surface needs no march. The header's
    // y, z and w are the image's table, slot and write.
    PassHeader header = GetPassHeader();
    ImageRef image = { header.y, header.z, header.w, 0u };
    if (!is_sky_left(image, uint2(pixel)))
    {
        target.Store(id.xy, float4(0.0));
        return;
    }

    GpuView view = LoadConstants<GpuView>(constants.view.id);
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

// The part of the sky that each surface of the view sees, in each channel of the image that the shading reads, where
// it multiplies into the earlier writes: layer 0 for the opaque surface of the pixel, the layers after it for the
// transparency's layers. An opaque surface that the earlier writes leave none of the sky's light takes 0, so that a
// room pays no march. The sky takes 1. The header's x is the constants, and y, z and w the image's table, slot and
// write.
[shader("compute")]
[numthreads(8, 8, 1)]
public void cs_sky_visibility(uint3 id : SV_DispatchThreadID)
{
    ScreenVisibilityConstants constants = LoadConstants<ScreenVisibilityConstants>();
    uint2 pixel = id.xy;
    if (pixel.x >= constants.width || pixel.y >= constants.height)
        return;

    PassHeader header = GetPassHeader();
    ImageRef image = { header.y, header.z, header.w, 0u };
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    SkyOcclusionConstants occlusion = LoadConstants<SkyOcclusionConstants>(constants.occlusion);
    float depth = constants.depth.Load(pixel, 0).r;
    float visibility = 1.0;
    if (depth > 0.0)
    {
        visibility = 0.0;
        if (is_sky_left(image, pixel))
        {
            float3 world_position = get_world_position(view, int2(pixel), depth);
            bool is_porous = is_porous_normal_flag(constants.normals.Load(pixel, 0).a);
            float3 N = get_depth_normal(view, constants.depth, int2(pixel), depth);
            visibility = get_sky_occlusion(occlusion, world_position, N, is_porous, float2(pixel) + 0.5,
                view.depth_ndc_to_view_z(depth));
        }
    }

    image.Store(pixel, 0u, float4(visibility, visibility, visibility, 1.0));

    // A glass takes the sky's light through it too, so each layer marches whatever the earlier writes left.
    for (uint layer = 0u; layer < LAYER_COUNT; layer++)
    {
        float layer_depth;
        float3 N;
        uint mesh_flags;
        if (!LoadLayerPoint(constants.layers, pixel, layer, layer_depth, N, mesh_flags))
            continue;

        float3 world_position = get_world_position(view, int2(pixel), layer_depth);
        float layer_visibility = get_sky_occlusion(occlusion, world_position, N,
            (mesh_flags & MESH_FLAGS_POROUS_BIT) != 0u, float2(pixel) + 0.5,
            view.depth_ndc_to_view_z(layer_depth));
        image.Store(pixel, layer + 1u, float4(layer_visibility, layer_visibility, layer_visibility, 1.0));
    }
}
