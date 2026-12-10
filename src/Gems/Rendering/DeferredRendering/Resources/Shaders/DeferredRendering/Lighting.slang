// The lighting: each opaque and masked surface of the prepass in one deferred pass, and each layer of the transparency
// (DeferredRendering/Transparency.slang), lit by the clustered lights, the sky and the light that bounces. A port of the fragment of Bevy's
// crates/bevy_pbr/src/render/pbr.wesl with pbr_input_from_standard_material of
// crates/bevy_pbr/src/render/pbr_fragment.wesl, and of crates/bevy_pbr/src/deferred/deferred_lighting.wesl with
// pbr_input_from_deferred_gbuffer of crates/bevy_pbr/src/deferred/functions.wesl, Bevy v0.20.1, MIT or Apache-2.0
// (THIRD-PARTY-NOTICES.md).
//
// Changes from the source: the material shader gives the surface; the occlusion of the material's texture and of the
// ambient occlusion are multiplied, as Bevy does; the stripes of a failure lie over a surface whose material partly
// failed, with its text; a debug view shows one part of the surface in place of the light; and Bevy's MAY_DISCARD
// shader def is an entry point of its own for a masked material, so that an opaque one never discards and keeps the
// early depth test.
module "DeferredRendering/Lighting";
import Core.Heap;
import Scene.MaterialSurface;
import Scene.View;
import Scene.Lights;
import Shading.Mesh;
import Shading.DepthNormal;
import Shading.PbrFunctions;
import Shading.Occlusion;
import Shading.GBuffer;

// The deferred lighting of the surfaces that the prepass drew: the fragment of Bevy's
// crates/bevy_pbr/src/deferred/deferred_lighting.wesl with pbr_input_from_deferred_gbuffer of
// crates/bevy_pbr/src/deferred/functions.wesl. The light adds to the emissive light that the prepass wrote.
[shader("pixel")]
public float4 DrawDeferredLightingPixel(float4 position : SV_Position) : SV_Target0
{
    DrawConstants constants = LoadDrawConstants();
    int2 pixel = int2(position.xy);
    float4 frag_coord = float4(position.xy, constants.depth.Load(pixel, 0).r, 1.0);

    // The sky has no surface.
    if (frag_coord.z <= 0.0)
        return float4(0.0);

    GpuView view = LoadView(constants);
    Lights lights = LoadLights(constants);
    MaterialSurface surface = ReadGBuffer(constants.surface_base, constants.surface_properties, constants.normals, pixel);
    float3 world_position = get_world_position(view, pixel, frag_coord.z);
    float4 color = ShadePoint(constants, view, lights, frag_coord, world_position, surface, 0u);
    return float4(color.rgb, 0.0);
}

// Lights a surface at a point of the view, or shows a debug view of it: the deferred lighting and the light of the
// transparency's layers share it.
public float4 ShadePoint(
    DrawConstants constants,
    GpuView view,
    Lights lights,
    float4 frag_coord,
    float3 world_position,
    MaterialSurface surface,
    uint layer)
{
    PbrInput pbr_input;
    pbr_input.material = surface.material;
    pbr_input.layer = layer;
    pbr_input.is_orthographic = view.is_orthographic();
    pbr_input.world_position = float4(world_position, 1.0);
    pbr_input.V = calculate_view(view, pbr_input.world_position, pbr_input.is_orthographic);
    pbr_input.frag_coord = frag_coord;
    pbr_input.N = surface.N;

    // Bevy's pbr_input_from_standard_material: the diffuse occlusion is the least of the material's texture and the
    // ambient occlusion's, and the specular occlusion is the ambient occlusion's alone.
    SurfaceOcclusion occlusion = get_surface_occlusion(
        constants.features.surface_occlusion,
        uint2(frag_coord.xy),
        layer,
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
    case DebugView.EnvironmentVisibility:
        color = float4(float3(get_environment_visibility(constants.features, pbr_input).r), 1.0);
        break;
    case DebugView.DirectionalVisibility:
        color = float4(float3(constants.features.directional_visibility.Load(uint2(frag_coord.xy), layer).r), 1.0);
        break;
    case DebugView.SurfaceOcclusion:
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
