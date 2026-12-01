// The sky behind a view: a port of crates/bevy_core_pipeline/src/skybox/skybox.wesl, with coords_to_viewport_uv of
// crates/bevy_pbr/src/render/utils.wesl, Bevy v0.20.1, MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
// The draw tests the depth with greater or equal, and writes no depth: the triangle is at depth 0, so it draws only
// where the prepass found no surface.
//
// Changes from the source:
// - The fragment evaluates Godot's sky (Sky/ProceduralSky.slang) along the ray, with the light's disc, where Bevy
//   samples a cube texture. So the disc is as sharp as the view's pixels.
// - Magic's sky has no rotation, so Bevy's skybox transform is left out, and its world directions are those of the sky
//   as they are: Bevy's negated z is for its cube textures.
// - Bevy's brightness is the sky's luminance_multiplier, in the sky's light; the view's exposure multiplies it here.
// - The exposed light is clamped to HALF_MAX, as the colour target is a half float and the disc of the sun is brighter.
// - The view and the sky's constants come from the heap: the pass header holds the sky's constants in x and the view's
//   row in y.
module "Sky/Skybox";
import Core.Heap;
import Core.Pass;
import ForwardRendering.View;
import Sky.ProceduralSky;

public struct VertexOutput
{
    public float4 position : SV_Position;
}

/// returns the (0-1, 0-1) position within the given viewport for the current buffer coords .
/// buffer coords can be obtained from `@builtin(position).xy`.
/// the view uniform struct contains the current camera viewport in `view.viewport`.
/// topleft = 0,0
float2 coords_to_viewport_uv(float2 position, float4 viewport)
{
    return (position - viewport.xy) / viewport.zw;
}

float3 coords_to_ray_direction(GpuView view, float2 position, float4 viewport)
{
    // Using world positions of the fragment and camera to calculate a ray direction
    // breaks down at large translations. This code only needs to know the ray direction.
    // The ray direction is along the direction from the camera to the fragment position.
    // In view space, the camera is at the origin, so the view space ray direction is
    // along the direction of the fragment position - (0,0,0) which is just the
    // fragment position.
    // Use the position on the near clipping plane to avoid -inf world position
    // because the far plane of an infinite reverse projection is at infinity.
    float4 view_position_homogeneous = mul(
        float4(coords_to_viewport_uv(position, viewport) * float2(2.0, -2.0) + float2(-1.0, 1.0), 1.0, 1.0),
        view.view_from_clip);

    float3 view_ray_direction = view_position_homogeneous.xyz / view_position_homogeneous.w;

    // Transforming the view space ray direction by the view matrix, transforms the
    // direction to world space. Note that the w element is set to 0.0, as this is a
    // vector direction, not a position, That causes the matrix multiplication to ignore
    // the translations from the view matrix.
    float3 ray_direction = view.direction_view_to_world(view_ray_direction);

    return normalize(ray_direction);
}

//  3 |  2.
//  2 |  :  `.
//  1 |  x-----x.
//  0 |  |  s  |  `.
// -1 |  0-----x.....1
//    +---------------
//      -1  0  1  2  3
//
// The axes are clip-space x and y. The region marked s is the visible region.
// The digits in the corners of the right-angled triangle are the vertex
// indices.
[shader("vertex")]
VertexOutput skybox_vertex(uint vertex_index : SV_VertexID)
{
    // See the explanation above for how this works.
    float2 clip_position = float2(float(vertex_index & 1u), float((vertex_index >> 1u) & 1u)) * 4.0 - float2(1.0);

    VertexOutput out;
    out.position = float4(clip_position, 0.0, 1.0);
    return out;
}

[shader("pixel")]
float4 skybox_fragment(VertexOutput in) : SV_Target0
{
    PassHeader header = GetPassHeader();
    SkyConstants sky = LoadConstants<SkyConstants>(header.x);
    GpuView view = LoadConstants<GpuView>(header.y);
    float3 ray_direction = coords_to_ray_direction(view, in.position.xy, view.viewport);

    float3 out = procedural_sky(sky, ray_direction, true);
    return float4(min(out * view.exposure, HALF_MAX), 1.0);
}
