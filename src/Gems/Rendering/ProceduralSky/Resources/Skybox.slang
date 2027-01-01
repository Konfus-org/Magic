// The sky behind a view: a port of crates/bevy_core_pipeline/src/skybox/skybox.wesl, with coords_to_viewport_uv of
// crates/bevy_pbr/src/render/utils.wesl, Bevy v0.20.1, MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
// The draw tests the depth with greater or equal, and writes no depth: the triangle is at depth 0, so it draws only
// where the prepass found no surface.
//
// Changes from the source:
// - The vertex stage is Core's full-screen triangle (DrawFullscreenVertex in Core/Output.slang), which is at depth 0 as
//   Bevy's skybox_vertex is. The fragment reads only the position of it.
// - The fragment evaluates Godot's sky (ProceduralSky/ProceduralSky.slang) along the ray, with the light's disc, where Bevy
//   samples a cube texture. So the disc is as sharp as the view's pixels. A view that captures the light round a point
//   has no disc, as the sky's cube has none: the directional light already gives the disc's light to what the capture
//   lights, so a disc in the capture would count the sun twice.
// - Magic's sky has no rotation, so Bevy's skybox transform is left out, and its world directions are those of the sky
//   as they are: Bevy's negated z is for its cube textures.
// - Bevy's brightness is the sky's luminance_multiplier, in the sky's light; the view's exposure multiplies it here.
// - The exposed light is clamped to HALF_MAX, as the color target is a half float and the disc of the sun is brighter.
// - The view and the sky's constants come from the heap: the pass header holds the sky's constants in x, the view's
//   row in y, and in z 1 where the view draws the disc.
module "ProceduralSky/Skybox";
import Magic.Core.Pass;
import Magic.View.View;
import ProceduralSky.ProceduralSky;

public struct VertexOutput
{
    public float4 position : SV_Position;
}

// Bevy's skybox_fragment.
[shader("pixel")]
float4 DrawSkyboxPixel(VertexOutput in) : SV_Target0
{
    GpuConstants header = GetPassHeader();
    SkyConstants sky = LoadConstants<SkyConstants>(header.x);
    GpuView view = LoadConstants<GpuView>(header.y);
    // Bevy's coords_to_ray_direction: in view space the camera is at the origin, so the ray goes along the position of
    // the fragment on the near plane, at a depth of 1. A world position would break down at large translations, and
    // the far plane of an infinite reverse projection is at infinity.
    float3 view_ray = view.position_ndc_to_view(view.frag_coord_to_ndc(float4(in.position.xy, 1.0, 1.0)));
    float3 ray_direction = normalize(view.direction_view_to_world(view_ray));

    float3 out = procedural_sky(sky, ray_direction, header.z != 0u);
    return float4(min(out * view.exposure, HALF_MAX), 1.0);
}
