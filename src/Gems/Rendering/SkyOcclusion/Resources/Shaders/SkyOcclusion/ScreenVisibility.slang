// The part of the sky that each solid surface of the view sees, at half the size of the view. The forward shading reads
// it with a depth-aware filter (get_screen_sky_visibility in ForwardRendering/SkyOcclusion.slang) in place of a march
// for each pixel. The pass runs each frame, after the prepass.
//
// The normal of the surface comes from the depths (ForwardRendering/DepthNormal.slang). The prepass keeps only the
// normal of the normal map, which can point along a wall and move the march past the wall's end.
module "SkyOcclusion/ScreenVisibility";
import Core.Heap;
import Core.Pass;
import ForwardRendering.View;
import ForwardRendering.DepthNormal;
import ForwardRendering.SkyOcclusion;
import ForwardRendering.SkyOcclusionEffect;

// The twin of ScreenVisibilityConstants in the gem's Renderer.cs.
public struct ScreenVisibilityConstants
{
    public ViewRef view;
    // The depth of the prepass.
    public TextureRef depth;
    // The properties of the prepass: alpha is 1 where the surface does not read this pass.
    public TextureRef properties;
    // The constants of the sky's occlusion.
    public uint occlusion;
    // The half-size target: the part of the sky in red, and the depth along the view in green, 0 for none.
    public uint target;
    // The pixels of the view.
    public uint width;
    public uint height;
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
    if (depth <= 0.0 || constants.properties.Load(pixel, 0).a > 0.5)
    {
        target.Store(id.xy, float4(0.0));
        return;
    }

    GpuView view = LoadConstants<GpuView>(constants.view.id);
    float3 center = get_world_position(view, pixel, depth);
    // Where the volumes leave none of the sky's light, the shading does not ask for its occlusion.
    SkyVolumeLight volumes = get_sky_volumes(view, center);
    if (volumes.diffuse <= 0.0 && volumes.specular <= 0.0)
    {
        target.Store(id.xy, float4(0.0));
        return;
    }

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
