// The depth, normal and motion prepass of the opaque meshes: a port of the fragment of Bevy's
// crates/bevy_pbr/src/prepass/prepass.wesl and the material prepass of crates/bevy_pbr/src/render/pbr_prepass.wesl,
// Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source: the material evaluates the normal-mapped normal and the alpha for any material shader, and
// the normal, the motion vector and the fields of Bevy's deferred gbuffer that the screen-space reflections read are
// always written. Those fields are deferred_gbuffer_from_pbr_input's of crates/bevy_pbr/src/deferred/functions.wesl,
// unpacked into two RGBA8 targets, as Magic's heap has images of floats only: its first word (the base colour in sRGB
// and the perceptual roughness) and its third (the reflectance, the metallic and the occlusion), with no clearcoat. Bevy's MAY_DISCARD shader def is an entry point of its own for a
// masked material, so that the prepass of an opaque one never discards and keeps the early depth test.
module "ForwardRendering/Prepass";
import Core.Heap;
import Material.IMaterial;
import Surface.Surface;
import ForwardRendering.MaterialSurface;
import ForwardRendering.View;
import ForwardRendering.Scene;
import ForwardRendering.Mesh;

public struct PrepassTargets
{
    // Bevy's normal prepass: the world normal as n * 0.5 + 0.5.
    public float4 normal : SV_Target0;
    // Bevy's motion vector prepass: the motion of the fragment since the last frame, in UV units.
    public float2 motion_vector : SV_Target1;
    // Bevy's deferred gbuffer's first word: the base colour in sRGB and the perceptual roughness.
    public float4 deferred_base : SV_Target2;
    // Bevy's deferred gbuffer's third word: the reflectance, the metallic and the occlusion.
    public float4 deferred_properties : SV_Target3;
}

[shader("pixel")]
public PrepassTargets DrawPrepassPixel<TMaterial : IMaterial>(MeshVaryings in, bool is_front : SV_IsFrontFace)
{
    return Prepass<TMaterial>(in, is_front, false);
}

// The prepass of a masked material: Bevy's prepass with MAY_DISCARD.
[shader("pixel")]
public PrepassTargets DrawMaskedPrepassPixel<TMaterial : IMaterial>(MeshVaryings in, bool is_front : SV_IsFrontFace)
{
    return Prepass<TMaterial>(in, is_front, true);
}

PrepassTargets Prepass<TMaterial : IMaterial>(MeshVaryings in, bool is_front, bool may_discard)
{
    ForwardConstants constants = LoadForwardConstants();
    GpuView view = LoadView(constants);
    SceneConstants scene = LoadScene(constants);
    GpuInstance instance = scene.instances[in.instance_index];
    MaterialSurface surface = EvaluateMaterial<TMaterial>(view, scene, instance, in, is_front);

    // Bevy's prepass_alpha_discard of a masked material.
    if (may_discard && IsCutOut(surface))
        discard;

    return WritePrepass(view, in, surface);
}

// The prepass targets of a surface that a material gave at a fragment. An impostor gem calls it with the surface of its
// atlas.
public PrepassTargets WritePrepass(GpuView view, MeshVaryings in, MaterialSurface surface)
{
    PrepassTargets out;
    out.normal = float4(surface.N * 0.5 + float3(0.5), 1.0);

    float4 clip_position_t = mul(float4(in.world_position, 1.0), view.unjittered_clip_from_world);
    float2 clip_position = clip_position_t.xy / clip_position_t.w;
    float4 previous_clip_position_t = mul(float4(in.previous_world_position, 1.0), view.prev_unjittered_clip_from_world);
    float2 previous_clip_position = previous_clip_position_t.xy / previous_clip_position_t.w;
    // These motion vectors are used as offsets to UV positions and are stored in the range -1,1 to allow offsetting
    // from the one corner to the diagonally-opposite corner in UV coordinates, in either direction. A difference
    // between diagonally-opposite corners of clip space is in the range -2,2, so this needs to be scaled by 0.5. And
    // the V direction goes down where clip space y goes up, so y needs to be flipped.
    out.motion_vector = (clip_position - previous_clip_position) * float2(0.5, -0.5);

    // deferred_gbuffer_from_pbr_input: only monochrome occlusion and specular are supported, through Rec. 709's
    // luminance coefficients.
    StandardMaterial material = surface.material;
    float3 rec_709_coeffs = float3(0.2126, 0.7152, 0.0722);
    float reflectance = dot(material.reflectance, rec_709_coeffs);
    float3 base_color_srgb = pow(material.base_color.rgb, float3(1.0 / 2.2));
    out.deferred_base = float4(base_color_srgb, material.perceptual_roughness);
    out.deferred_properties = float4(reflectance, material.metallic, surface.occlusion, 0.0);
    return out;
}

// The depth of an opaque draw, as a shadow map takes it: Bevy's shadow pass, which has no fragment of its own for an
// opaque material. It does nothing, so the depth test runs early.
[shader("pixel")]
public void DrawDepthPixel(MeshVaryings in)
{
}

// The depth of a masked draw, as a shadow map takes it: Bevy's prepass_alpha_discard.
[shader("pixel")]
public void DrawMaskedDepthPixel<TMaterial : IMaterial>(MeshVaryings in, bool is_front : SV_IsFrontFace)
{
    ForwardConstants constants = LoadForwardConstants();
    GpuView view = LoadView(constants);
    SceneConstants scene = LoadScene(constants);
    GpuInstance instance = scene.instances[in.instance_index];
    if (IsCutOut(EvaluateMaterial<TMaterial>(view, scene, instance, in, is_front)))
        discard;
}
