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
module "ForwardRendering/View";
import Effect.IPointEffect;

// The twin of GpuView in View.cs.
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
    // The rows of the volumes that scale the sky's light (ForwardRendering/SkyOcclusionEffect.slang); a count of 0
    // for a view that has none, such as a shadow view.
    public PointEffectsRef sky_occlusion_effects;
    // The rows of the volumes that set the ambient light (ForwardRendering/AmbientEffect.slang).
    public PointEffectsRef ambient_effects;
}

// What a pass gets: the view's row in the heap.
public struct ViewRef
{
    public uint id;
}

public extension GpuView
{
    public float3 position_world_to_view(float3 world_pos) { return mul(float4(world_pos, 1.0), view_from_world).xyz; }

    public float3 position_view_to_world(float3 view_pos) { return mul(float4(view_pos, 1.0), world_from_view).xyz; }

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

    public float3 position_world_to_prev_view(float3 world_pos) { return mul(float4(world_pos, 1.0), prev_view_from_world).xyz; }

    public float3 position_world_to_prev_ndc(float3 world_pos)
    {
        float4 ndc_pos = mul(float4(world_pos, 1.0), prev_clip_from_world);
        return ndc_pos.xyz / ndc_pos.w;
    }

    public float perspective_camera_near() { return clip_from_view[3][2]; }

    // The view z of a depth: positive in front of the camera, where Bevy's is negative.
    public float depth_ndc_to_view_z(float ndc_depth) { return perspective_camera_near() / ndc_depth; }

    public float view_z_to_depth_ndc(float view_z) { return perspective_camera_near() / view_z; }

    public float2 frag_coord_to_uv(float2 frag_coord) { return (frag_coord - viewport.xy) / viewport.zw; }

    public float3 frag_coord_to_ndc(float4 frag_coord) { return float3(uv_to_ndc(frag_coord_to_uv(frag_coord.xy)), frag_coord.z); }

    public float2 ndc_to_frag_coord(float2 ndc) { return ndc_to_uv(ndc) * viewport.zw; }

    // Whether the projection is orthographic: Bevy's view.clip_from_view[3].w == 1.0.
    public bool is_orthographic() { return clip_from_view[3][3] == 1.0; }
}

public float2 ndc_to_uv(float2 ndc) { return ndc * float2(0.5, -0.5) + float2(0.5, 0.5); }

public float2 uv_to_ndc(float2 uv) { return uv * float2(2.0, -2.0) + float2(-1.0, 1.0); }
