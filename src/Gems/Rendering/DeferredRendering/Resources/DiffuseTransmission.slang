// The light that goes through a thin surface, such as a leaf, and leaves it diffuse: the parts of apply_pbr_lighting
// of Bevy's crates/bevy_pbr/src/render/pbr_functions.wesl that STANDARD_MATERIAL_DIFFUSE_TRANSMISSION turns on, Bevy
// v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The parts are one function, which apply_pbr_lighting of PbrFunctions.slang calls. They add in the order of the
//   source.
// - The directional light, the ambient light and the sky light the back of the surface. The point, spot and rect
//   lights do not: the LocalLightVisibility image holds their shadows for the front alone.
// - The second lobe moves back along the normal of the normal map, as the G-buffer holds no other.
// - The light of the sky is scaled by the part that the EnvironmentVisibility image lets through, and by the diffuse
//   occlusion.
// - The ambient part is added for each surface, also for one with no diffuse transmission.
module "DeferredRendering/DiffuseTransmission";
import Magic.Surface.MaterialSurface;
import DeferredRendering.Lights;
import DeferredRendering.PbrLighting;
import DeferredRendering.EnvironmentLight;
import DeferredRendering.Transmission;

// The light that the surface lets through from its back. directional_visibility is the part of the directional light
// that reaches the surface, and sky_visibility the part of the sky's light that the surface lets through.
public float3 get_diffuse_transmitted_light(
    GpuLights lights,
    EnvironmentMapRef environment,
    StandardMaterial material,
    float4 world_position,
    float3 N,
    float3 V,
    float directional_visibility,
    float3 ambient_color,
    float sky_visibility,
    float3 diffuse_occlusion)
{
    float diffuse_transmission = material.diffuse_transmission;

    // Diffuse transmissive strength is inversely related to metallicity and specular transmission, but directly related to diffuse transmission
    float3 diffuse_transmissive_color = material.base_color.rgb * (1.0 - material.metallic) * (1.0 - material.specular_transmission) * diffuse_transmission;

    float3 transmitted_light = float3(0.0);

    // NOTE: We use the diffuse transmissive color, the second Lambertian lobe's calculated
    // world position, inverted normal and view vectors, and the following simplified
    // values for a fully diffuse transmitted light contribution approximation:
    //
    // roughness = 1.0;
    // NdotV = 1.0;
    // R = vec3<f32>(0.0) // doesn't really matter
    // F_ab = vec2<f32>(0.1)
    // F0 = vec3<f32>(0.0)
    // Magic: the image holds the transmitted shadow where the surface faces away from the light
    // (CascadedShadows/SunShadows.slang).
    if (lights.n_directional_lights > 0u && diffuse_transmission > 0.0)
    {
        // Calculate the world position of the second Lambertian lobe used for diffuse transmission, by subtracting material thickness
        float4 diffuse_transmissive_lobe_world_position = world_position - float4(N, 0.0) * material.thickness;

        LightingInput transmissive_lighting_input;
        transmissive_lighting_input.layers[LAYER_BASE].NdotV = 1.0;
        transmissive_lighting_input.layers[LAYER_BASE].N = -N;
        transmissive_lighting_input.layers[LAYER_BASE].R = float3(0.0);
        transmissive_lighting_input.layers[LAYER_BASE].perceptual_roughness = 1.0;
        transmissive_lighting_input.layers[LAYER_BASE].roughness = 1.0;
        transmissive_lighting_input.P = diffuse_transmissive_lobe_world_position.xyz;
        transmissive_lighting_input.V = -V;
        transmissive_lighting_input.diffuse_color = diffuse_transmissive_color;
        transmissive_lighting_input.metallic = 0.0;
        transmissive_lighting_input.F0_dielectric = float3(0.0);
        transmissive_lighting_input.F0_metallic = float3(0.0);
        transmissive_lighting_input.F0 = float3(0.0);
        transmissive_lighting_input.F_ab = float2(0.1);

        float3 transmitted_light_contrib = directional_light(lights.directional_lights[0], transmissive_lighting_input, true);
        transmitted_light += transmitted_light_contrib * directional_visibility;
    }

    // NOTE: We use the diffuse transmissive color, the second Lambertian lobe's calculated
    // world position, inverted normal and view vectors, and the following simplified
    // values for a fully diffuse transmitted light contribution approximation:
    //
    // perceptual_roughness = 1.0;
    // NdotV = 1.0;
    // F0 = vec3<f32>(0.0)
    // diffuse_occlusion = vec3<f32>(1.0)
    // Magic: ambient_light with F0 of 0 gives its diffuse part alone.
    transmitted_light += EnvBRDFApprox(diffuse_transmissive_color, F_AB(1.0, 1.0)) * ambient_color;

    if (diffuse_transmission > 0.0)
    {
        EnvironmentMapLight transmitted_environment_light = get_transmitted_environment_light(environment, material, world_position, N, V);
        // Magic: the sky light that reaches the back of a leaf goes through the same crown as the light that reaches
        // its front, so it takes the same diffuse occlusion as the reflected sky light. Bevy leaves it unoccluded.
        transmitted_light += transmitted_environment_light.diffuse * diffuse_transmissive_color
            * sky_visibility * diffuse_occlusion;
    }

    return transmitted_light;
}
