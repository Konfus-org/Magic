// The lighting: each sorted mesh in a forward pass, and each opaque and masked surface of the prepass in one deferred
// pass, lit by the clustered lights, the sky and the light that bounces. A port of the fragment of Bevy's
// crates/bevy_pbr/src/render/pbr.wesl with pbr_input_from_standard_material of
// crates/bevy_pbr/src/render/pbr_fragment.wesl, and of crates/bevy_pbr/src/deferred/deferred_lighting.wesl with
// pbr_input_from_deferred_gbuffer of crates/bevy_pbr/src/deferred/functions.wesl, Bevy v0.20.1, MIT or Apache-2.0
// (THIRD-PARTY-NOTICES.md).
//
// Changes from the source: the material shader gives the surface; the occlusion of the material's texture and of the
// ambient occlusion are multiplied, as Bevy does; the stripes of a failure lie over a surface whose material partly
// failed, with its text, as dev's deferred renderer drew them; a debug view shows one part of the surface in place of the light; and Bevy's MAY_DISCARD shader def is an
// entry point of its own for a masked material, so that an opaque one never discards and keeps the early depth test.
module "ForwardRendering/Forward";
import Core.Heap;
import Material.IMaterial;
import Surface.Surface;
import ForwardRendering.MaterialSurface;
import ForwardRendering.View;
import ForwardRendering.Scene;
import ForwardRendering.Lights;
import ForwardRendering.Mesh;
import ForwardRendering.DepthNormal;
import ForwardRendering.PbrFunctions;
import ForwardRendering.AmbientOcclusion;
import ForwardRendering.Failures;
import ForwardRendering.SkyOcclusion;
import ForwardRendering.SkyOcclusionEffect;
import ForwardRendering.ContactShadows;
import ForwardRendering.Shadows;

// The parts of a surface that a debug view shows, as ForwardDebugViews in C# numbers them.
public enum DebugView : uint
{
    Final = 0,
    Albedo = 1,
    Normal = 2,
    Roughness = 3,
    Metalness = 4,
    Occlusion = 5,
    // What a white diffuse surface reflects of the light that reaches it indirectly, as Cycles' Diffuse Indirect pass.
    IndirectDiffuse = 6,
    Emissive = 7,
    // The base colour with the light the surface gives off, with no other light.
    Unlit = 8,
    // All the light that a white, rough, non-metal surface reflects.
    LightingOnly = 9,
    // The views of the gems that fill the forward pass's seams, which those gems register.
    SkyVisibility = 10,
    ShadowCascades = 11,
    AmbientOcclusionRaw = 12,
    BentNormal = 13,
    // How much of the sky occlusion effect holds at each surface.
    SkyVolumeWeight = 14,
    // The part of the directional light that the contact shadows leave.
    ContactShadows = 15,
}

[shader("pixel")]
public float4 DrawForwardPixel<TMaterial : IMaterial>(MeshVaryings in, bool is_front : SV_IsFrontFace) : SV_Target0
{
    return Forward<TMaterial>(in, is_front);
}

// The deferred lighting of the surfaces that the prepass drew: the fragment of Bevy's
// crates/bevy_pbr/src/deferred/deferred_lighting.wesl with pbr_input_from_deferred_gbuffer of
// crates/bevy_pbr/src/deferred/functions.wesl. The light adds to the emissive light that the prepass wrote.
[shader("pixel")]
public float4 DrawDeferredLightingPixel(float4 position : SV_Position) : SV_Target0
{
    ForwardConstants constants = LoadForwardConstants();
    int2 pixel = int2(position.xy);
    float4 frag_coord = float4(position.xy, constants.depth.Load(pixel, 0).r, 1.0);

    // The sky has no surface.
    if (frag_coord.z <= 0.0)
        return float4(0.0);

    GpuView view = LoadView(constants);
    Lights lights = LoadLights(constants);
    float4 base_rough = constants.deferred_base.Load(pixel, 0);
    float4 props = constants.deferred_properties.Load(pixel, 0);
    float4 normal = constants.normals.Load(pixel, 0);

    MaterialSurface surface;
    surface.material = standard_material_new();
    surface.material.base_color = float4(pow(base_rough.rgb, float3(2.2)), 1.0);
    surface.material.perceptual_roughness = base_rough.a;
    // The prepass wrote the emissive light into the picture.
    surface.material.emissive = float4(0.0);
    surface.material.reflectance = float3(props.r);
    surface.material.metallic = props.g;
    surface.occlusion = props.b;
    surface.N = normalize(normal.xyz * 2.0 - 1.0);

    uint mesh_flags = MESH_FLAGS_SHADOW_RECEIVER_BIT | MESH_FLAGS_IN_PREPASS_BIT;
    if (normal.a > 0.5)
        mesh_flags |= MESH_FLAGS_POROUS_TO_SKY_BIT;

    float3 world_position = view.position_ndc_to_world(view.frag_coord_to_ndc(frag_coord));
    // Magic: Bevy's pbr.world_normal is N, as its gbuffer has no other normal. The shadows and the sky's occlusion
    // need the normal of the surface itself, which the depths give.
    float3 world_normal = get_depth_normal(view, constants.depth, pixel, frag_coord.z);
    float4 color = ShadePoint(constants, view, lights, mesh_flags, frag_coord, world_position, world_normal, surface);
    return float4(color.rgb, 0.0);
}

// The emissive light of a surface that the prepass writes into the picture, as the view shows it: the light of
// apply_pbr_lighting, the emissive colour alone in the debug views that show it, and none in the other debug views.
public float3 GetEmissiveLight(ForwardConstants constants, GpuView view, StandardMaterial material)
{
    switch ((DebugView)constants.debug_view)
    {
    case DebugView.Emissive:
    case DebugView.Unlit:
        return material.emissive.rgb;
    case DebugView.Albedo:
    case DebugView.Normal:
    case DebugView.Roughness:
    case DebugView.Metalness:
    case DebugView.Occlusion:
    case DebugView.IndirectDiffuse:
    case DebugView.LightingOnly:
    case DebugView.SkyVisibility:
    case DebugView.ShadowCascades:
    case DebugView.AmbientOcclusionRaw:
    case DebugView.BentNormal:
    case DebugView.SkyVolumeWeight:
    case DebugView.ContactShadows:
        return float3(0.0);
    default:
        // We need to divide the emissive light by the exposure, since Bevy's emissive is in nits.
        return material.emissive.rgb * lerp(1.0, view.exposure, material.emissive.a);
    }
}

float4 Forward<TMaterial : IMaterial>(MeshVaryings in, bool is_front)
{
    ForwardConstants constants = LoadForwardConstants();
    GpuView view = LoadView(constants);
    SceneConstants scene = LoadScene(constants);
    Lights lights = LoadLights(constants);
    GpuInstance instance = scene.instances[in.instance_index];
    MaterialSurface surface = EvaluateMaterial<TMaterial>(view, scene, instance, in, is_front);
    surface.material.base_color = alpha_discard(surface.material.flags, surface.material.alpha_cutoff, surface.material.base_color, false);
    return ShadeSurface(constants, view, scene, lights, instance, in, is_front, surface);
}

// Lights a surface that a material gave at a fragment of a sorted draw, and shows a failure or a debug view over it:
// the rest of Bevy's pbr fragment after pbr_input_from_standard_material.
float4 ShadeSurface(
    ForwardConstants constants,
    GpuView view,
    SceneConstants scene,
    Lights lights,
    GpuInstance instance,
    MeshVaryings in,
    bool is_front,
    MaterialSurface surface)
{
    // A failure of the instance's model, material or texture flashes over its surface, with its text.
    if (instance.failure != 0u)
        ApplyFailure(view, in.position.xy, constants.time_sec, instance, scene.meshes[instance.mesh], LoadFailure(scene.failures, instance.failure), surface);

    // Bevy's pbr_input_from_standard_material: the thickness is scaled for a mesh that is squished.
    surface.material.thickness *= length(mul((float3x3)instance.world_from_local, surface.N));

    return ShadePoint(constants, view, lights, instance.flags, in.position, in.world_position,
        GetWorldNormal(in, is_front, instance.flags), surface);
}

// Lights a surface at a point of the view, or shows a debug view of it: the forward shading of a sorted draw and the
// deferred lighting share it.
public float4 ShadePoint(
    ForwardConstants constants,
    GpuView view,
    Lights lights,
    uint mesh_flags,
    float4 frag_coord,
    float3 world_position,
    float3 world_normal,
    MaterialSurface surface)
{
    PbrInput pbr_input;
    pbr_input.material = surface.material;
    pbr_input.flags = mesh_flags;
    pbr_input.is_orthographic = view.is_orthographic();
    pbr_input.world_position = float4(world_position, 1.0);
    pbr_input.V = calculate_view(view, pbr_input.world_position, pbr_input.is_orthographic);
    pbr_input.frag_coord = frag_coord;
    pbr_input.world_normal = world_normal;
    pbr_input.N = surface.N;

    // Bevy's pbr_input_from_standard_material: the diffuse occlusion is the least of the material's texture and the
    // ambient occlusion's, and the specular occlusion is the ambient occlusion's alone.
    SurfaceOcclusion occlusion = get_surface_occlusion(
        constants.features.ambient_occlusion,
        view,
        frag_coord.xy,
        world_position,
        surface.material.base_color.rgb,
        pbr_input.N,
        reflect(-pbr_input.V, pbr_input.N),
        surface.material.perceptual_roughness);
    pbr_input.diffuse_occlusion = min(float3(surface.occlusion), occlusion.diffuse);
    pbr_input.specular_occlusion = occlusion.specular;
    pbr_input.bent_normal = occlusion.bent_normal;

    float4 color;
    switch ((DebugView)constants.debug_view)
    {
    case DebugView.Albedo:
        color = float4(surface.material.base_color.rgb, 1.0);
        break;
    case DebugView.Normal:
        color = float4(surface.N * 0.5 + 0.5, 1.0);
        break;
    case DebugView.Roughness:
        color = float4(float3(surface.material.perceptual_roughness), 1.0);
        break;
    case DebugView.Metalness:
        color = float4(float3(surface.material.metallic), 1.0);
        break;
    case DebugView.Occlusion:
        color = float4(pbr_input.diffuse_occlusion, 1.0);
        break;
    case DebugView.IndirectDiffuse:
        color = float4(indirect_diffuse_light(view, lights, constants.features, pbr_input), 1.0);
        break;
    case DebugView.Emissive:
        color = float4(surface.material.emissive.rgb, 1.0);
        break;
    case DebugView.Unlit:
        color = float4(surface.material.base_color.rgb + surface.material.emissive.rgb, 1.0);
        break;
    case DebugView.SkyVisibility:
        color = float4(float3(get_sky_occlusion(constants.features.sky_occlusion, world_position,
            pbr_input.world_normal, (mesh_flags & MESH_FLAGS_POROUS_TO_SKY_BIT) != 0u)), 1.0);
        break;
    case DebugView.SkyVolumeWeight:
        color = float4(float3(get_sky_volumes(view, world_position).weight), 1.0);
        break;
    case DebugView.ContactShadows:
        color = float4(float3(get_contact_shadow(constants.features.contact_shadows, view, frag_coord.xy, world_position)), 1.0);
        break;
    case DebugView.ShadowCascades:
    {
        float view_z = view.position_world_to_view(world_position).z;
        color = float4(lights.n_directional_lights > 0u
            ? cascade_debug_visualization(surface.material.base_color.rgb,
                with_fitted_cascades(constants.features.shadows, lights.directional_lights[0]), view_z)
            : surface.material.base_color.rgb, 1.0);
        break;
    }
    case DebugView.AmbientOcclusionRaw:
        color = float4(occlusion.diffuse, 1.0);
        break;
    case DebugView.BentNormal:
        color = float4(occlusion.bent_normal * 0.5 + 0.5, 1.0);
        break;
    case DebugView.LightingOnly:
    {
        PbrInput white = pbr_input;
        white.material.base_color = float4(1.0);
        white.material.metallic = 0.0;
        white.material.perceptual_roughness = 1.0;
        white.material.emissive = float4(0.0, 0.0, 0.0, 1.0);
        color = apply_pbr_lighting(view, lights, constants.features, white);
        break;
    }
    default:
        color = apply_pbr_lighting(view, lights, constants.features, pbr_input);
        break;
    }


    // Bevy's main_pass_post_lighting_processing, which has no fog here.
    return premultiply_alpha(surface.material.flags, color);
}

// A solid failure: the colour of what failed, in place of the surface. The renderer flashes it.
public struct FailureSurface : IMaterial
{
    public float3 color;

    public SurfaceOutputs Evaluate(SurfaceInputs inputs)
    {
        SurfaceOutputs surface;
        surface.baseColor = float3(0.0);
        surface.normal = inputs.normal;
        surface.roughness = 1.0;
        surface.metalness = 0.0;
        surface.emissive = color;
        surface.occlusion = 1.0;
        surface.alpha = 1.0;
        return surface;
    }
}
