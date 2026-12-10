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
import Scene.View;
import Sky.ProceduralSky;

public struct VertexOutput
{
    public float4 position : SV_Position;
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
    // Bevy's coords_to_ray_direction: in view space the camera is at the origin, so the ray goes along the position of
    // the fragment on the near plane, at a depth of 1. A world position would break down at large translations, and
    // the far plane of an infinite reverse projection is at infinity.
    float3 view_ray = view.position_ndc_to_view(view.frag_coord_to_ndc(float4(in.position.xy, 1.0, 1.0)));
    float3 ray_direction = normalize(view.direction_view_to_world(view_ray));

    float3 out = procedural_sky(sky, ray_direction, true);
    return float4(min(out * view.exposure, HALF_MAX), 1.0);
}
