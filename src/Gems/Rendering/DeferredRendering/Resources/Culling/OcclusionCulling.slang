// Occlusion culling utility functions: a port of Bevy's crates/bevy_pbr/src/render/occlusion_culling.wesl, Bevy
// v0.20.1, MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The depth pyramid is a heap reference, and its count of levels is a parameter, as the heap gives no count.
// - The level and the texels of a load are clamped to the pyramid. wgpu clamps an out-of-range textureLoad and a
//   negative float-to-u32 conversion, and Vulkan does neither, so this keeps the source's results.
module "DeferredRendering/Culling/OcclusionCulling";
import Magic.Core.Heap;

public float2 get_aabb_size_in_pixels(float4 aabb, TextureRef depth_pyramid)
{
    float2 depth_pyramid_size_mip_0 = float2(depth_pyramid.GetSize(0u));
    float aabb_width_pixels = (aabb.z - aabb.x) * depth_pyramid_size_mip_0.x;
    float aabb_height_pixels = (aabb.w - aabb.y) * depth_pyramid_size_mip_0.y;
    return float2(aabb_width_pixels, aabb_height_pixels);
}

public float get_occluder_depth(
    float4 aabb, float2 aabb_pixel_size, TextureRef depth_pyramid, uint depth_pyramid_levels)
{
    float aabb_width_pixels = aabb_pixel_size.x;
    float aabb_height_pixels = aabb_pixel_size.y;

    int depth_level = max(0, int(ceil(log2(max(aabb_width_pixels, aabb_height_pixels)))));
    depth_level = min(depth_level, int(depth_pyramid_levels) - 1);
    uint2 depth_pyramid_size = depth_pyramid.GetSize(uint(depth_level));
    uint2 aabb_top_left = uint2(max(aabb.xy * float2(depth_pyramid_size), float2(0.0)));

    float depth_quad_a = LoadPyramid(depth_pyramid, aabb_top_left, depth_pyramid_size, depth_level);
    float depth_quad_b = LoadPyramid(depth_pyramid, aabb_top_left + uint2(1u, 0u), depth_pyramid_size, depth_level);
    float depth_quad_c = LoadPyramid(depth_pyramid, aabb_top_left + uint2(0u, 1u), depth_pyramid_size, depth_level);
    float depth_quad_d = LoadPyramid(depth_pyramid, aabb_top_left + uint2(1u, 1u), depth_pyramid_size, depth_level);
    return min(min(depth_quad_a, depth_quad_b), min(depth_quad_c, depth_quad_d));
}

// The texel of a level of the pyramid, with the texel clamped to the level as wgpu clamps a textureLoad.
float LoadPyramid(TextureRef depth_pyramid, uint2 texel, uint2 size, int level)
{
    return depth_pyramid.Load(int2(min(texel, size - 1u)), level).x;
}
