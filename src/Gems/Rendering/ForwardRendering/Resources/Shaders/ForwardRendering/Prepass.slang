// The depth, normal and motion prepass of the opaque meshes: a port of the fragment of Bevy's
// crates/bevy_pbr/src/prepass/prepass.wesl and the material prepass of crates/bevy_pbr/src/render/pbr_prepass.wesl,
// Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source: the material evaluates the normal-mapped normal and the alpha for any material shader, and
// the normal, the motion vector and Bevy's deferred gbuffer are always written. The gbuffer is
// deferred_gbuffer_from_pbr_input's of crates/bevy_pbr/src/deferred/functions.wesl, unpacked into targets of floats:
// its first word (the base colour in sRGB and the perceptual roughness), its second (the emissive light, in the
// view's picture, with the exposure applied) and its third (the reflectance, the metallic and the occlusion), with no
// clearcoat. Its normal is the normal prepass's, and its one flag, porous to the sky, is that target's alpha. A failure
// flashes over the surface here, as the deferred lighting has no instance. Bevy's MAY_DISCARD shader def is an entry
// point of its own for a masked material, so that the prepass of an opaque one never discards and keeps the early
// depth test.
module "ForwardRendering/Prepass";
import Core.Heap;
import Material.IMaterial;
import Surface.Surface;
import ForwardRendering.MaterialSurface;
import ForwardRendering.View;
import ForwardRendering.Scene;
import ForwardRendering.Mesh;
import ForwardRendering.Failures;
import ForwardRendering.Forward;

public struct PrepassTargets
{
    // Bevy's normal prepass: the world normal as n * 0.5 + 0.5. The alpha is 1 for an instance that is porous to the
    // sky, Bevy's deferred flags.
    public float4 normal : SV_Target0;
    // Bevy's motion vector prepass: the motion of the fragment since the last frame, in UV units.
    public float2 motion_vector : SV_Target1;
    // Bevy's deferred gbuffer's first word: the base colour in sRGB and the perceptual roughness.
    public float4 deferred_base : SV_Target2;
    // Bevy's deferred gbuffer's third word: the reflectance, the metallic and the occlusion.
    public float4 deferred_properties : SV_Target3;
    // Bevy's deferred gbuffer's second word, the emissive light, in the view's picture: the deferred lighting adds the
    // other light to it.
    public float4 emissive : SV_Target4;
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

    return WritePrepass(constants, view, scene, instance, in, surface);
}

// The prepass targets of a surface that a material gave at a fragment. An impostor gem calls it with the surface of its
// atlas.
public PrepassTargets WritePrepass(
    ForwardConstants constants,
    GpuView view,
    SceneConstants scene,
    GpuInstance instance,
    MeshVaryings in,
    MaterialSurface surface)
{
    // A failure of the instance's model, material or texture flashes over its surface, with its text.
    if (instance.failure != 0u)
        ApplyFailure(view, in.position.xy, constants.time_sec, instance, scene.meshes[instance.mesh], LoadFailure(scene.failures, instance.failure), surface);

    float porous = (instance.flags & MESH_FLAGS_POROUS_TO_SKY_BIT) != 0u ? 1.0 : 0.0;
    PrepassTargets out;
    out.normal = float4(surface.N * 0.5 + float3(0.5), porous);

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
    // A porous surface does not read the half-size map of the sky's occlusion, so that pass leaves its pixels.
    out.deferred_properties = float4(reflectance, material.metallic, surface.occlusion, porous);
    out.emissive = float4(GetEmissiveLight(constants, view, material), 1.0);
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
