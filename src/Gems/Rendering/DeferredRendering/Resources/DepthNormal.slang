// The normal of a surface of the view from the depths around its pixel: XeGTAO_CalculateEdges, XeGTAO_CalculateNormal
// and XeGTAO_ComputeViewspaceNormal of Intel XeGTAO, Source/Rendering/Shaders/XeGTAO.hlsli, commit
// a5b1686c7ea37788eeb3576b5be47f7c03db532c, Copyright (C) 2016-2021 Intel Corporation, MIT (THIRD-PARTY-NOTICES.md).
// The prepass keeps only the normal of the normal map. A pass that needs the normal of the surface itself takes it
// from here.
//
// Changes from the source:
// - The normal turns from the view to the world at the end. The positions stay in the view, about the camera: a
//   position in the world far from the origin has too few bits for the step between two pixels.
// - The five depths are loads, not two gathers. A pixel past the edge of the view takes the surface of the pixel
//   on the other side, carried on in a line. The source's sampler repeats the depth at the edge, which is a surface
//   that faces the camera, and it tilts the normal of the pixels at the edge.
// - The normal turns to the camera at the end. The source has it from the handedness of its view space.
module "DeferredRendering/DepthNormal";
import Magic.Core.Heap;
import Magic.View.View;

float4 calculate_edges(float center_z, float left_z, float right_z, float top_z, float bottom_z)
{
    float4 edges_lrtb = float4(left_z, right_z, top_z, bottom_z) - center_z;

    float slope_lr = (edges_lrtb.y - edges_lrtb.x) * 0.5;
    float slope_tb = (edges_lrtb.w - edges_lrtb.z) * 0.5;
    float4 edges_lrtb_slope_adjusted = edges_lrtb + float4(slope_lr, -slope_lr, slope_tb, -slope_tb);
    edges_lrtb = min(abs(edges_lrtb), abs(edges_lrtb_slope_adjusted));
    return saturate(1.25 - edges_lrtb / (center_z * 0.011));
}

float3 calculate_normal(float4 edges_lrtb, float3 center, float3 left, float3 right, float3 top, float3 bottom)
{
    float4 accepted_normals = saturate(float4(edges_lrtb.x * edges_lrtb.z, edges_lrtb.z * edges_lrtb.y,
        edges_lrtb.y * edges_lrtb.w, edges_lrtb.w * edges_lrtb.x) + 0.01);

    left = normalize(left - center);
    right = normalize(right - center);
    top = normalize(top - center);
    bottom = normalize(bottom - center);

    float3 normal = accepted_normals.x * cross(left, top)
        + accepted_normals.y * cross(top, right)
        + accepted_normals.z * cross(right, bottom)
        + accepted_normals.w * cross(bottom, left);
    return normalize(normal);
}

public float3 get_world_position(GpuView view, int2 pixel, float depth)
{
    return view.position_ndc_to_world(view.frag_coord_to_ndc(float4(float2(pixel) + 0.5, depth, 1.0)));
}

float3 get_view_position(GpuView view, int2 pixel, float depth)
{
    return view.position_ndc_to_view(view.frag_coord_to_ndc(float4(float2(pixel) + 0.5, depth, 1.0)));
}

// The place in the view and the depth along the view, in w, of the surface at a pixel. The sky's depth of 0 becomes a
// small one, so its distance is large and not infinite.
float4 load_surface(GpuView view, TextureRef depth, int2 pixel)
{
    float pixel_depth = max(depth.Load(pixel, 0).r, 1e-7);
    return float4(get_view_position(view, pixel, pixel_depth), view.depth_ndc_to_view_z(pixel_depth));
}

// The surfaces of the two pixels beside a pixel, as load_surface gives them.
struct SurfacePair
{
    float4 before;
    float4 after;
}

// The surfaces of the two pixels beside a pixel along step. One that is past the edge of the view carries the other
// on in a line through center.
SurfacePair load_pair(GpuView view, TextureRef depth, int2 pixel, int2 step, float4 center)
{
    int2 last = int2(view.viewport.zw) - 1;
    bool has_before = all(pixel - step >= int2(0));
    bool has_after = all(pixel + step <= last);
    SurfacePair pair;
    pair.before = has_before ? load_surface(view, depth, pixel - step) : center;
    pair.after = has_after ? load_surface(view, depth, pixel + step) : center;
    if (!has_before && has_after)
        pair.before = 2.0 * center - pair.after;
    if (!has_after && has_before)
        pair.after = 2.0 * center - pair.before;
    return pair;
}

// The normal of the surface at a pixel, in the world and towards the camera, from its depth and the depths of the
// four pixels beside it.
public float3 get_depth_normal(GpuView view, TextureRef depth, int2 pixel, float center_depth)
{
    float4 center = float4(get_view_position(view, pixel, center_depth), view.depth_ndc_to_view_z(center_depth));
    SurfacePair across = load_pair(view, depth, pixel, int2(1, 0), center);
    SurfacePair down = load_pair(view, depth, pixel, int2(0, 1), center);
    float4 edges = calculate_edges(center.w, across.before.w, across.after.w, down.before.w, down.after.w);
    float3 N = calculate_normal(
        edges, center.xyz, across.before.xyz, across.after.xyz, down.before.xyz, down.after.xyz);
    // The camera is at the origin of the view.
    return view.direction_view_to_world(dot(N, center.xyz) > 0.0 ? -N : N);
}
