// The view that a pass draws: a port of Bevy's View (crates/bevy_render/src/view.wesl), the previous view of the
// prepass (crates/bevy_pbr/src/prepass/bindings.wesl) and the view transformations
// (crates/bevy_pbr/src/render/view_transformations.wesl), Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - Magic is left-handed with +Z forward, and its vectors are rows: a point goes to clip space as
//   mul(float4(p, 1), clip_from_world). A matrix index m[i][j] reads the same entry as Bevy's m[i][j].
// - So a point in front of the camera has a positive view z, where Bevy's is negative. The functions that use the
//   view z take this sign.
// - The previous view of the prepass is in the same struct, and the color grading is not (the post effects own it).
// - depth_ndc_to_view_z is ToViewZ of Core/Math.slang with the view's near plane.
module "Magic/View/View";
import Magic.Core.Math;

// The twin of GpuView in GpuView.cs.
public struct GpuView
{
    public float4x4 clip_from_world;
    public float4x4 unjittered_clip_from_world;
    public float4x4 world_from_clip;
    public float4x4 world_from_view;
    public float4x4 view_from_world;
    public float4x4 clip_from_view;
    public float4x4 view_from_clip;
    public float4x4 prev_view_from_world;
    public float4x4 prev_clip_from_world;
    public float4x4 prev_unjittered_clip_from_world;
    public float4x4 prev_clip_from_view;
    public float3 world_position;
    public float exposure;
    // The pixels of the target that the view draws: x, y, width and height.
    public float4 viewport;
    // The planes of the frustum, each as its normal into the frustum and its distance: left, right, bottom, top,
    // near and far. A far plane at infinity is (0, 0, 0, 1).
    public float4 frustum[6];
    // The sub-pixel offset of this frame's projection, in pixels.
    public float2 jitter;
    public float mip_bias;
    public uint frame_count;
    // The part of the output's size that the view draws at: 1 when nothing upscales the view.
    public float render_scale;
    // 1 for the view of a light, whose impostors show the view nearest the light; 0 for a camera, whose impostors show
    // the one view next to the horizon.
    public uint is_light_view;
}

// What a pass gets: the view's row in the heap.
public struct ViewRef
{
    public uint id;
}

public extension GpuView
{
    public float3 position_world_to_view(float3 world_pos) { return mul(float4(world_pos, 1.0), view_from_world).xyz; }

    public float3 position_ndc_to_world(float3 ndc_pos)
    {
        float4 world_pos = mul(float4(ndc_pos, 1.0), world_from_clip);
        return world_pos.xyz / world_pos.w;
    }

    public float3 position_ndc_to_view(float3 ndc_pos)
    {
        float4 view_pos = mul(float4(ndc_pos, 1.0), view_from_clip);
        return view_pos.xyz / view_pos.w;
    }

    public float3 direction_view_to_world(float3 view_dir) { return mul(float4(view_dir, 0.0), world_from_view).xyz; }

    public float3 direction_world_to_view(float3 world_dir) { return mul(float4(world_dir, 0.0), view_from_world).xyz; }

    public float4 position_world_to_clip(float3 world_pos) { return mul(float4(world_pos, 1.0), clip_from_world); }

    public float3 position_world_to_ndc(float3 world_pos)
    {
        float4 ndc_pos = mul(float4(world_pos, 1.0), clip_from_world);
        return ndc_pos.xyz / ndc_pos.w;
    }

    public float3 position_world_to_prev_view(float3 world_pos)
    {
        return mul(float4(world_pos, 1.0), prev_view_from_world).xyz;
    }

    public float3 position_world_to_prev_ndc(float3 world_pos)
    {
        float4 ndc_pos = mul(float4(world_pos, 1.0), prev_clip_from_world);
        return ndc_pos.xyz / ndc_pos.w;
    }

    public float perspective_camera_near() { return clip_from_view[3][2]; }

    // The view z of a depth: positive in front of the camera, where Bevy's is negative.
    public float depth_ndc_to_view_z(float ndc_depth) { return ToViewZ(ndc_depth, perspective_camera_near()); }

    public float3 frag_coord_to_ndc(float4 frag_coord)
    {
        return float3(uv_to_ndc((frag_coord.xy - viewport.xy) / viewport.zw), frag_coord.z);
    }

    // Whether the projection is orthographic: Bevy's view.clip_from_view[3].w == 1.0.
    public bool is_orthographic() { return clip_from_view[3][3] == 1.0; }
}

public float2 ndc_to_uv(float2 ndc) { return ndc * float2(0.5, -0.5) + float2(0.5, 0.5); }

public float2 uv_to_ndc(float2 uv) { return uv * float2(2.0, -2.0) + float2(-1.0, 1.0); }
