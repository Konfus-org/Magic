// The light that a transmissive surface lets through: a port of Bevy's crates/bevy_pbr/src/transmission.wesl and of
// the noise and spiral of crates/bevy_pbr/src/render/utils.wesl, Bevy v0.20.1, MIT or Apache-2.0
// (THIRD-PARTY-NOTICES.md).
//
// get_transmitted_environment_light and apply_specular_transmission are the specular transmission parts of
// apply_pbr_lighting of crates/bevy_pbr/src/render/pbr_functions.wesl, which calls them (PbrFunctions.slang).
//
// Changes from the source: the view, the background and the prepass depth are passed in; the background is always
// HDR, as Magic tonemaps after the frame; and the blur always takes Bevy's fallback of 8 taps. The noise and the taps
// of the spiral are GetInterleavedGradientNoise and SpiralOffsets of Core/Noise.slang. The limit of a bright tap is
// normalised with NormalizeSafe, as a rejected tap is zero.
module "DeferredRendering/Transmission";
import Magic.Core.Noise;
import Magic.Core.Math;
import Magic.Core.Heap;
import Magic.View.View;
import Magic.Surface.MaterialSurface;
import DeferredRendering.PbrLighting;
import DeferredRendering.EnvironmentLight;

// What the transmission samples: the opaque picture of the view, and the prepass depth.
public struct TransmissionInputs
{
    public TextureRef background;
    public TextureRef depth;
    public SamplerRef sampler;
}

// The IOR impacts how much a single microfacet refracts incoming light. In turn this changes how "wide" the
// distribution of output ray directions is and how rough the BRDF should be. This function scales the roughness toward
// 0.0 as IOR tends towards 1.0, while leaving the default roughness for IOR = 1.5. Adapted from Khronos
// gltf-Sample-Renderer.
public float ior_corrected_roughness(float roughness, float ior)
{
    return roughness * clamp(ior * 2.0 - 2.0, 0.0, 1.0);
}

public float3 specular_transmissive_light(
    GpuView view,
    TransmissionInputs inputs,
    float4 world_position,
    float3 frag_coord,
    float view_z,
    float3 N,
    float3 V,
    float3 F0,
    float ior,
    float thickness,
    float perceptual_roughness,
    float3 specular_transmissive_color,
    float3 transmitted_environment_light_specular)
{
    // Calculate the ratio between refraction indexes. Assume air/vacuum for the space outside the mesh
    float eta = 1.0 / ior;

    // Calculate incidence vector (opposite to view vector) and its dot product with the mesh normal
    float3 I = -V;
    float NdotI = dot(N, I);

    // Calculate refracted direction using Snell's law
    float k = 1.0 - eta * eta * (1.0 - NdotI * NdotI);
    float3 T = eta * I - (eta * NdotI + sqrt(k)) * N;

    // Calculate the exit position of the refracted ray, by propagating refracted direction through thickness
    float3 exit_position = world_position.xyz + T * thickness;

    // Transform exit_position into clip space
    float4 clip_exit_position = mul(float4(exit_position, 1.0), view.clip_from_world);

    // Scale / offset position so that coordinate is in right space for sampling transmissive background texture
    float2 subview_position = (clip_exit_position.xy / clip_exit_position.w) * float2(0.5, -0.5) + 0.5;
    float2 viewport_origin = view.viewport.xy;
    float2 viewport_size = view.viewport.zw;
    float2 full_size = float2(inputs.background.GetSize(0u));
    float2 offset_position = (subview_position * viewport_size + viewport_origin) / full_size;

    // Fetch background color
    float4 background_color;

    float transmission_roughness = ior_corrected_roughness(perceptual_roughness, ior);
    if (transmission_roughness == 0.0)
    {
        // If transmission roughness is zero, we can use a faster approach without the blur.
        background_color = fetch_transmissive_background_non_rough(view, inputs, offset_position, frag_coord);
    }
    else
    {
        background_color = fetch_transmissive_background(
            view, inputs, offset_position, frag_coord, view_z, transmission_roughness);
    }

    // Compensate for exposure, since the background color is coming from an already exposure-adjusted texture
    background_color = float4(background_color.rgb / view.exposure, background_color.a);

    // Dot product of the refracted direction with the exit normal (Note: We assume the exit normal is the entry normal
    // but inverted)
    float MinusNdotT = dot(-N, T);

    // Calculate 1.0 - fresnel factor (how much light is _NOT_ reflected, i.e. how much is transmitted)
    float3 F = float3(1.0) - fresnel(F0, MinusNdotT);

    // Calculate final color by applying fresnel multiplied specular transmissive color to a mix of background color and
    // transmitted specular environment light
    return F * specular_transmissive_color
        * lerp(transmitted_environment_light_specular, background_color.rgb, background_color.a);
}

// Whether the prepass holds something nearer than the fragment at uv: Bevy's prepass_utils::prepass_depth test.
bool is_in_front(GpuView view, TransmissionInputs inputs, float2 uv, float frag_depth)
{
    int2 texel = int2(uv * view.viewport.zw);
    return inputs.depth.Load(texel, 0).r > frag_depth;
}

public float4 fetch_transmissive_background_non_rough(
    GpuView view, TransmissionInputs inputs, float2 offset_position, float3 frag_coord)
{
    float4 background_color = inputs.background.SampleLevel(inputs.sampler, offset_position, 0.0);

    // Use depth prepass data to reject values that are in front of the current fragment
    if (is_in_front(view, inputs, offset_position, frag_coord.z))
        background_color.a = 0.0;

    return background_color;
}

public float4 fetch_transmissive_background(
    GpuView view, TransmissionInputs inputs, float2 offset_position, float3 frag_coord, float view_z,
    float transmission_roughness)
{
    // Calculate view aspect ratio, used to scale offset so that it's proportionate
    float aspect = view.viewport.z / view.viewport.w;

    // Calculate how “blurry” the transmission should be. Blur intensity is:
    // - proportional to the square of `perceptual_roughness`
    // - reduced for IOR < 1.5 (through `transmission_roughness`)
    // - proportional to the inverse of view z
    float blur_intensity = (transmission_roughness * transmission_roughness) / view_z;

    int num_taps = 8; // Fallback to 8 taps, if not specified
    int num_spirals = int(ceil(float(num_taps) / 8.0));
    float random_angle = GetInterleavedGradientNoise(frag_coord.xy, view.frame_count);
    // Pixel checkerboard pattern (helps make the interleaved gradient noise pattern less visible)
    int pixel_checkboard = (int(frag_coord.x) + int(frag_coord.y) + int(view.frame_count)) % 2;

    float4 result = float4(0.0);
    for (int i = 0; i < num_taps; i = i + 1)
    {
        int current_spiral = (i >> 3u);
        float angle = (random_angle + float(current_spiral) / float(num_spirals)) * 2.0 * Pi;
        float2 m = float2(sin(angle), cos(angle));
        float2x2 rotation_matrix = float2x2(m.y, -m.x, m.x, m.y);

        // Get spiral offset. We go even first and then odd, so that the lowest quality possible (which does 4 taps)
        // still does a full spiral instead of just the first half of it.
        static const int order[8] = { 0, 2, 4, 6, 1, 3, 5, 7 };
        float2 spiral_offset = SpiralOffsets[order[i & 7]];

        // Make each consecutive spiral slightly smaller than the previous one
        spiral_offset *= 1.0 - (0.5 * float(current_spiral + 1) / float(num_spirals));

        // Rotate and correct for aspect ratio. Bevy's column matrix times a vector is the vector times the transpose.
        float2 rotated_spiral_offset = mul(spiral_offset, rotation_matrix) * float2(1.0, aspect);

        // Calculate final offset position, with blur and spiral offset
        float2 modified_offset_position = offset_position
            + rotated_spiral_offset * blur_intensity * (1.0 - float(pixel_checkboard) * 0.1);

        // Sample the view transmission texture at the offset position + noise offset, to get the background color
        float4 sample = inputs.background.SampleLevel(inputs.sampler, modified_offset_position, 0.0);

        // Use depth prepass data to reject values that are in front of the current fragment
        if (is_in_front(view, inputs, modified_offset_position, frag_coord.z))
            sample = float4(0.0);

        // As blur intensity grows higher, gradually limit *very bright* color RGB values towards a maximum length of
        // 1.0 to prevent stray “firefly” pixel artifacts.
        // Magic: a black sample, such as a rejected one, has no direction. A limit of 1 leaves it black.
        float3 normalized_rgb = NormalizeSafe(sample.rgb, float3(1.0));
        result += float4(min(sample.rgb, normalized_rgb / saturate(blur_intensity / 2.0)), sample.a);
    }

    result /= float(num_taps);
    return result;
}

// The light of the sky on the exit side of a transmissive surface: its diffuse part for the light through a leaf
// (DiffuseTransmission.slang), and its specular part for the light through glass.
public EnvironmentMapLight get_transmitted_environment_light(
    EnvironmentMapRef environment,
    StandardMaterial material,
    float4 world_position,
    float3 N,
    float3 V)
{
    float perceptual_roughness = material.perceptual_roughness;
    float roughness = perceptualRoughnessToRoughness(perceptual_roughness);

    // NOTE: We use the diffuse transmissive color, inverted normal and view vectors, and the following simplified
    // values for the transmitted environment light, so that the environment map is sampled for the exit side.
    float3 T = -normalize(V + refract(V, -N, 1.0 / material.ior) * material.thickness);

    LightingInput transmissive_environment_light_input;
    transmissive_environment_light_input.diffuse_color = float3(1.0);
    transmissive_environment_light_input.layers[LAYER_BASE].NdotV = 1.0;
    transmissive_environment_light_input.P = world_position.xyz;
    transmissive_environment_light_input.layers[LAYER_BASE].N = -N;
    transmissive_environment_light_input.V = V;
    transmissive_environment_light_input.layers[LAYER_BASE].R = T;
    transmissive_environment_light_input.layers[LAYER_BASE].perceptual_roughness = perceptual_roughness;
    transmissive_environment_light_input.layers[LAYER_BASE].roughness = roughness;
    transmissive_environment_light_input.metallic = 0.0;
    transmissive_environment_light_input.F0_dielectric = float3(1.0);
    transmissive_environment_light_input.F0_metallic = float3(0.0);
    transmissive_environment_light_input.F_ab = float2(0.1);

    return environment_map_light(environment, transmissive_environment_light_input, -N);
}

// Adds the light that a surface with a specular transmission, such as glass, lets through to transmitted_light, and
// gives the sum after the material took its part of it. transmitted_sky_light is the specular light of the sky on the
// exit side (get_transmitted_environment_light), and sky_visibility the part of it that the surface lets through.
public float3 apply_specular_transmission(
    GpuView view,
    TransmissionInputs inputs,
    StandardMaterial material,
    float4 world_position,
    float3 frag_coord,
    float view_z,
    float3 N,
    float3 V,
    float3 F0,
    float3 transmitted_sky_light,
    float sky_visibility,
    float3 transmitted_light)
{
    float thickness = material.thickness;
    float3 specular_transmissive_color = material.specular_transmission * material.base_color.rgb;

    // we'll use the specular component of the transmitted environment light in the call to
    // `specular_transmissive_light()` below
    float3 specular_transmitted_environment_light = transmitted_sky_light * specular_transmissive_color
        * sky_visibility;

    transmitted_light += specular_transmissive_light(
        view,
        inputs,
        world_position,
        frag_coord,
        view_z,
        N,
        V,
        F0,
        material.ior,
        thickness,
        material.perceptual_roughness,
        specular_transmissive_color,
        specular_transmitted_environment_light);

    if ((material.flags & STANDARD_MATERIAL_FLAGS_ATTENUATION_ENABLED_BIT) != 0u
        && material.attenuation_distance != 0.0)
    {
        // We reuse the `atmospheric_fog()` function here, as it's fundamentally equivalent to the attenuation
        // that takes place inside the material volume, and will allow us to eventually hook up subsurface
        // scattering more easily
        float3 transmittance = pow(material.attenuation_color.rgb, float3(thickness / material.attenuation_distance));
        transmitted_light *= transmittance;
    }

    return transmitted_light;
}
