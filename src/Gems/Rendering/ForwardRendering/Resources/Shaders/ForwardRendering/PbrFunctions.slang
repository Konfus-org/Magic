// The lighting of a standard surface by every light and the sky: a port of apply_pbr_lighting
// and its helpers of Bevy's crates/bevy_pbr/src/render/pbr_functions.wesl, and of ambient_light of
// crates/bevy_pbr/src/render/pbr_ambient.wesl, Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - Only the base layer, no lightmaps, contact shadows, irradiance volumes, diffuse transmission, rect lights or fog,
//   which Magic's materials and scenes do not have.
// - The sky's diffuse light is scaled by how much of the sky the point sees.
// - The view, the lights and the features are passed in, as Magic reads them from the heap.
module "ForwardRendering/PbrFunctions";
import Core.Heap;
import ForwardRendering.MaterialSurface;
import ForwardRendering.View;
import ForwardRendering.Lights;
import ForwardRendering.Scene;
import ForwardRendering.PbrLighting;
import ForwardRendering.Shadows;
import ForwardRendering.AmbientOcclusion;
import ForwardRendering.EnvironmentMap;
import ForwardRendering.SkyOcclusion;
import ForwardRendering.SkyOcclusionEffect;
import ForwardRendering.AmbientEffect;
import Effect.IPointEffect;
import ForwardRendering.ContactShadows;
import ForwardRendering.ScreenSpaceReflections;
import ForwardRendering.Transmission;

// Bevy's PbrInput, without the fields of the features that are not ported.
public struct PbrInput
{
    public StandardMaterial material;
    public float3 diffuse_occlusion;
    public float specular_occlusion;
    public float4 frag_coord;
    public float4 world_position;
    // Normalized world normal used for shadow mapping as normal-mapping is not used for shadow mapping
    public float3 world_normal;
    // Normalized normal-mapped world normal used for lighting
    public float3 N;
    // Normalized view vector in world space, pointing from the fragment world position toward the view world position
    public float3 V;
    // The unit direction in the world along which the unoccluded ambient light comes in: N where nothing occludes.
    public float3 bent_normal;
    public bool is_orthographic;
    public uint flags;
}

// What the lighting reads beyond the surface: the gems' features and the transmission's background.
public struct LightingFeatures
{
    public ShadowsRef shadows;
    public AmbientOcclusionRef ambient_occlusion;
    public EnvironmentMapRef environment;
    public TransmissionInputs transmission;
    public SkyOcclusionRef sky_occlusion;
    public ScreenSpaceReflectionsRef reflections;
    // The contact shadows of the view's directional light (ForwardRendering/ContactShadows.slang); 0 for none.
    public TextureRef contact_shadows;
}

public float3 calculate_view(GpuView view, float4 world_position, bool is_orthographic)
{
    float3 V;
    if (is_orthographic)
    {
        // Orthographic view vector
        V = normalize(float3(view.clip_from_world[0].z, view.clip_from_world[1].z, view.clip_from_world[2].z));
    }
    else
    {
        // Only valid for a perspective projection
        V = normalize(view.world_position.xyz - world_position.xyz);
    }
    return V;
}

// Diffuse strength is inversely related to metallicity, specular and diffuse transmission
public float3 calculate_diffuse_color(float3 base_color, float metallic, float specular_transmission, float diffuse_transmission)
{
    return base_color * (1.0 - metallic) * (1.0 - specular_transmission) * (1.0 - diffuse_transmission);
}

// Remapping [0,1] reflectance to F0
// See https://google.github.io/filament/Filament.md.html#materialsystem/parameterization/remapping
public float3 calculate_F0_dielectric(float3 reflectance)
{
    return 0.16 * reflectance * reflectance;
}

public float3 calculate_F0(float3 base_color, float metallic, float3 reflectance)
{
    return lerp(calculate_F0_dielectric(reflectance), base_color, metallic);
}

// A precomputed `NdotV` is provided because it is computed regardless, but `world_normal` and the view vector `V` are
// provided separately for more advanced uses. Unlike Bevy's, it also gives its diffuse part, which the ambient floor of
// apply_pbr_lighting counts.
public float3 ambient_light(
    float3 ambient_color,
    float4 world_position,
    float3 world_normal,
    float3 V,
    float NdotV,
    float3 diffuse_color,
    float3 specular_color,
    float perceptual_roughness,
    float3 occlusion,
    out float3 diffuse)
{
    float3 diffuse_ambient = EnvBRDFApprox(diffuse_color, F_AB(1.0, NdotV));
    float3 specular_ambient = EnvBRDFApprox(specular_color, F_AB(perceptual_roughness, NdotV));

    // No real world material has specular values under 0.02, so we use this range as a "pre-baked specular occlusion"
    // that extinguishes the fresnel term, for artistic control.
    // See: https://google.github.io/filament/Filament.md.html#specularocclusion
    float specular_occlusion = saturate(dot(specular_color, float3(50.0 * 0.33)));

    diffuse = diffuse_ambient * ambient_color * occlusion;
    return (diffuse_ambient + specular_ambient * specular_occlusion) * ambient_color * occlusion;
}

// The ambient light and its floor at a point, in nits for each channel.
public struct Ambient
{
    public float3 color;
    public float3 floor;
}

// The ambient light at a point: the frame's, moved towards that of the volumes that the point is in. The floor moves
// towards the larger of the frame's and the volumes'.
public Ambient get_ambient(GpuView view, Lights lights, float3 world_position)
{
    // The frame's floor: the light that no occlusion takes away. A floor that follows the eye's adaptation is its part
    // of the light that the adaptation shows as middle grey, 0.18 after the camera's exposure and the auto exposure's
    // stops.
    float3 floor = lights.ambient_floor.rgb;
    if (lights.ambient_floor.a != 0.0)
    {
        float stops = lights.adapted_exposure.id == 0u ? 0.0 : lights.adapted_exposure.Load<float>(0u);
        floor *= 0.18 / max(view.exposure * exp2(stops), 1e-30);
    }

    PointEffect<AmbientEffect> effect = GetPointEffect<AmbientEffect>(view.ambient_effects, world_position);
    Ambient ambient;
    ambient.color = lerp(lights.ambient_color.rgb, effect.value.color * effect.value.luminance, effect.weight);
    // A volume lifts the floor and does not lower it, so no shadow in a volume is darker than one outside it.
    ambient.floor = lerp(floor, max(floor, effect.value.color * effect.value.floor), effect.weight);
    return ambient;
}

// What a white diffuse surface reflects at a fragment of the light that reaches it indirectly: the indirect diffuse
// terms of apply_pbr_lighting with a diffuse colour of 1, which the IndirectDiffuse debug view shows.
public float3 indirect_diffuse_light(GpuView view, Lights lights, LightingFeatures features, PbrInput in)
{
    float3 white = float3(1.0);
    float NdotV = max(dot(in.N, in.V), 0.0001);
    LightingInput lighting_input;
    lighting_input.layers[LAYER_BASE].NdotV = NdotV;
    lighting_input.layers[LAYER_BASE].N = in.N;
    lighting_input.layers[LAYER_BASE].R = reflect(-in.V, in.N);
    lighting_input.layers[LAYER_BASE].perceptual_roughness = 1.0;
    lighting_input.layers[LAYER_BASE].roughness = 1.0;
    lighting_input.P = in.world_position.xyz;
    lighting_input.V = in.V;
    lighting_input.diffuse_color = white;
    lighting_input.metallic = 0.0;
    lighting_input.F0_dielectric = float3(0.0);
    lighting_input.F0_metallic = float3(0.0);
    lighting_input.F_ab = F_AB(1.0, NdotV);

    float3 light = float3(0.0);
    bool found_diffuse_indirect = false;
    EnvironmentMapLight environment_light = environment_map_light(features.environment, lighting_input, normalize(in.N + in.bent_normal), found_diffuse_indirect);
    float sky_visibility = get_sky_occlusion(features.sky_occlusion, in.world_position.xyz, in.world_normal,
        (in.flags & MESH_FLAGS_POROUS_TO_SKY_BIT) != 0u);
    SkyVolumeLight volumes = get_sky_volumes(view, in.world_position.xyz);
    light += environment_light.diffuse * in.diffuse_occlusion * sky_visibility * volumes.diffuse;
    Ambient ambient = get_ambient(view, lights, in.world_position.xyz);
    light += EnvBRDFApprox(white, F_AB(1.0, NdotV)) * ambient.color * in.diffuse_occlusion;
    light = max(light, ambient.floor);
    return light * view.exposure;
}

public float4 apply_pbr_lighting(GpuView view, Lights lights, LightingFeatures features, PbrInput in)
{
    float4 output_color = in.material.base_color;

    float4 emissive = in.material.emissive;

    // calculate non-linear roughness from linear perceptualRoughness
    float metallic = in.material.metallic;
    float perceptual_roughness = in.material.perceptual_roughness;
    float roughness = perceptualRoughnessToRoughness(perceptual_roughness);
    float ior = in.material.ior;
    float thickness = in.material.thickness;
    float3 reflectance = in.material.reflectance;
    float diffuse_transmission = in.material.diffuse_transmission;
    float specular_transmission = in.material.specular_transmission;

    float3 specular_transmissive_color = specular_transmission * in.material.base_color.rgb;

    float3 diffuse_occlusion = in.diffuse_occlusion;
    float specular_occlusion = in.specular_occlusion;

    // The normal of the flat face under the pixel, towards the viewer. The contact shadows need it: their ray starts
    // on the face, not on the smooth surface that in.N lights.
    float3 face_normal = normalize(cross(ddx(in.world_position.xyz), ddy(in.world_position.xyz)));
    face_normal = dot(face_normal, in.V) < 0.0 ? -face_normal : face_normal;

    // Neubelt and Pettineo 2013, "Crafting a Next-gen Material Pipeline for The Order: 1886"
    float NdotV = max(dot(in.N, in.V), 0.0001);
    float3 R = reflect(-in.V, in.N);

    float3 diffuse_color = calculate_diffuse_color(output_color.rgb, metallic, specular_transmission, diffuse_transmission);

    // Remapping [0,1] reflectance to F0
    // See https://google.github.io/filament/Filament.md.html#materialsystem/parameterization/remapping
    float3 F0 = calculate_F0(output_color.rgb, metallic, reflectance);
    float2 F_ab = F_AB(perceptual_roughness, NdotV);

    float3 direct_light = float3(0.0);

    // Transmitted Light (Specular and Diffuse)
    float3 transmitted_light = float3(0.0);

    // Pack all the values into a structure.
    LightingInput lighting_input;
    lighting_input.layers[LAYER_BASE].NdotV = NdotV;
    lighting_input.layers[LAYER_BASE].N = in.N;
    lighting_input.layers[LAYER_BASE].R = R;
    lighting_input.layers[LAYER_BASE].perceptual_roughness = perceptual_roughness;
    lighting_input.layers[LAYER_BASE].roughness = roughness;
    lighting_input.P = in.world_position.xyz;
    lighting_input.V = in.V;
    lighting_input.diffuse_color = diffuse_color;
    lighting_input.metallic = metallic;
    lighting_input.F0_dielectric = calculate_F0_dielectric(reflectance);
    lighting_input.F0_metallic = output_color.rgb;
    lighting_input.F_ab = F_ab;

    float view_z = view.position_world_to_view(in.world_position.xyz).z;
    uint cluster_index = lights.view_fragment_cluster_index(in.frag_coord.xy, view.viewport, view_z, in.is_orthographic);
    ClusterableObjectIndexRanges clusterable_object_index_ranges = lights.unpack_clusterable_object_index_ranges(cluster_index);

    // Each light below fetches its shadow only where its contribution is not zero: a shadow multiplies the
    // contribution, so a surface that faces away from the light, or is out of its range or its cone, needs none.

    // Point lights (direct)
    for (uint i = clusterable_object_index_ranges.first_point_light_index_offset;
         i < clusterable_object_index_ranges.first_spot_light_index_offset;
         i = i + 1u)
    {
        uint light_id = lights.get_clusterable_object_id(i);
        ClusteredLight light = lights.clustered_lights[light_id];

        float3 light_contrib = point_light(light, lighting_input, true);
        if (!any(light_contrib > 0.0))
            continue;

        float shadow = 1.0;
        if ((in.flags & MESH_FLAGS_SHADOW_RECEIVER_BIT) != 0u && (light.flags & POINT_LIGHT_FLAGS_SHADOWS_ENABLED_BIT) != 0u)
            shadow = fetch_point_shadow(features.shadows, light_id, light, in.world_position, in.world_normal, in.frag_coord.xy, view.frame_count);

        direct_light += light_contrib * shadow;
    }

    // Spot lights (direct)
    for (uint i = clusterable_object_index_ranges.first_spot_light_index_offset;
         i < clusterable_object_index_ranges.first_rect_light_index_offset;
         i = i + 1u)
    {
        uint light_id = lights.get_clusterable_object_id(i);
        ClusteredLight light = lights.clustered_lights[light_id];

        float3 light_contrib = spot_light(light, lighting_input, true);
        if (!any(light_contrib > 0.0))
            continue;

        float shadow = 1.0;
        if ((in.flags & MESH_FLAGS_SHADOW_RECEIVER_BIT) != 0u && (light.flags & POINT_LIGHT_FLAGS_SHADOWS_ENABLED_BIT) != 0u)
        {
            shadow = fetch_spot_shadow(features.shadows, light_id, light, in.world_position, in.world_normal, light.shadow_map_near_z, in.frag_coord.xy, view.frame_count);
        }

        direct_light += light_contrib * shadow;
    }

    // directional lights (direct)
    // The loop is unrolled over the most lights there can be, so each index into the array is a constant. An index
    // that is known only as the shader runs made the compiler keep the whole array in memory for each pixel, which
    // cost 8 ms of the forward pass at 2560 by 1440.
    uint n_directional_lights = lights.n_directional_lights;
    [unroll]
    for (uint i = 0u; i < MAX_DIRECTIONAL_LIGHTS; i = i + 1u)
    {
        if (i >= n_directional_lights)
            continue;

        DirectionalLight light = lights.directional_lights[i];

        float3 light_contrib = directional_light(light, lighting_input, true);
        if (!any(light_contrib > 0.0))
            continue;

        float shadow = 1.0;
        if ((in.flags & MESH_FLAGS_SHADOW_RECEIVER_BIT) != 0u && (light.flags & DIRECTIONAL_LIGHT_FLAGS_SHADOWS_ENABLED_BIT) != 0u)
            shadow = fetch_directional_shadow(features.shadows, i, light, in.world_position, in.world_normal, view_z, in.frag_coord.xy, view.frame_count);

        // Bevy's contact shadow of the light, where the shadow map leaves it lit. A face that points away from the
        // light takes none, which Bevy does not test: its ray starts inside the mesh and shadows the whole face, while
        // the smooth normal still lights a part of it. On a round mesh that drew the faces as steps along the edge of
        // the light. The light of that part then fades with the smooth normal alone, as it does without contact shadows.
        // A surface that the prepass does not draw takes none also: the mask at its pixel is that of the surface
        // behind it.
        if ((in.flags & MESH_FLAGS_SHADOW_RECEIVER_BIT) != 0u && (in.flags & MESH_FLAGS_IN_PREPASS_BIT) != 0u && shadow > 0.0
            && dot(face_normal, light.direction_to_light) > 0.0)
            shadow *= get_contact_shadow(features.contact_shadows, view, in.frag_coord.xy, in.world_position.xyz);

        direct_light += light_contrib * shadow;
    }

    // Ambient light (indirect)
    float3 indirect_light = float3(0.0);
    bool found_diffuse_indirect = false;

    // The diffuse part of the indirect light, which the ambient floor lifts.
    float3 indirect_diffuse = float3(0.0);

    // Environment map light (indirect)
    // The sky's diffuse light comes in along normalize(N + bent normal), as XeGTAO's sample's evaluateIBL reads it.
    EnvironmentMapLight environment_light = environment_map_light(features.environment, lighting_input, normalize(in.N + in.bent_normal), found_diffuse_indirect);
    // The volumes that scale the sky's light where its occlusion leaks, such as inside a building.
    SkyVolumeLight volumes = get_sky_volumes(view, in.world_position.xyz);
    // Where the volumes leave none of the sky's light, its occlusion has nothing to scale: a room pays no march.
    float sky_visibility = 0.0;
    if (volumes.diffuse > 0.0 || volumes.specular > 0.0 || specular_transmission > 0.0)
    {
        sky_visibility = get_sky_occlusion_at_pixel(features.sky_occlusion, in.world_position.xyz, in.world_normal,
            (in.flags & MESH_FLAGS_POROUS_TO_SKY_BIT) != 0u, in.frag_coord.xy, view_z);
    }

    indirect_diffuse += environment_light.diffuse * diffuse_occlusion * sky_visibility * volumes.diffuse;
    // If screen space reflections are going to be used for this material, only accumulate the diffuse part of the
    // environment map light. The SSR shader will accumulate the specular part (including the environment map fallback
    // if SSR misses).
    bool use_ssr = uses_screen_space_reflections(features.reflections, perceptual_roughness);
    if (!use_ssr)
        indirect_light += environment_light.specular * specular_occlusion * sky_visibility * volumes.specular;

    // Ambient light: Bevy adds it to the environment map light.
    float3 ambient_diffuse;
    Ambient ambient = get_ambient(view, lights, in.world_position.xyz);
    indirect_light += ambient_light(ambient.color, in.world_position, in.N, in.V, NdotV, diffuse_color, F0, perceptual_roughness, diffuse_occlusion, ambient_diffuse);

    // The ambient floor: the diffuse indirect light, with the ambient light's diffuse part, is at least the diffuse
    // colour times the floor's light, which no occlusion takes away, so no surface is pitch black. As the Source engine's
    // env_ambient_light, it lifts only what is darker than it.
    indirect_light += indirect_diffuse
        + max(diffuse_color * ambient.floor - indirect_diffuse - ambient_diffuse, float3(0.0));

    // we'll use the specular component of the transmitted environment light in the call to
    // `specular_transmissive_light()` below
    float3 specular_transmitted_environment_light = float3(0.0);
    if (specular_transmission > 0.0)
    {
        // NOTE: We use the diffuse transmissive color, inverted normal and view vectors, and the following simplified
        // values for the transmitted environment light, so that the environment map is sampled for the exit side.
        float3 T = -normalize(in.V + refract(in.V, -in.N, 1.0 / ior) * thickness);

        LightingInput transmissive_environment_light_input;
        transmissive_environment_light_input.diffuse_color = float3(1.0);
        transmissive_environment_light_input.layers[LAYER_BASE].NdotV = 1.0;
        transmissive_environment_light_input.P = in.world_position.xyz;
        transmissive_environment_light_input.layers[LAYER_BASE].N = -in.N;
        transmissive_environment_light_input.V = in.V;
        transmissive_environment_light_input.layers[LAYER_BASE].R = T;
        transmissive_environment_light_input.layers[LAYER_BASE].perceptual_roughness = perceptual_roughness;
        transmissive_environment_light_input.layers[LAYER_BASE].roughness = roughness;
        transmissive_environment_light_input.metallic = 0.0;
        transmissive_environment_light_input.F0_dielectric = float3(1.0);
        transmissive_environment_light_input.F0_metallic = float3(0.0);
        transmissive_environment_light_input.F_ab = float2(0.1);

        EnvironmentMapLight transmitted_environment_light = environment_map_light(features.environment, transmissive_environment_light_input, -in.N, false);
        specular_transmitted_environment_light = transmitted_environment_light.specular * specular_transmissive_color * sky_visibility;
    }

    float3 emissive_light = emissive.rgb * output_color.a;

    // We need to divide the emissive light by the exposure, since Bevy's emissive is in nits.
    emissive_light = emissive_light * lerp(1.0, view.exposure, emissive.a);

    // Total light
    if (specular_transmission > 0.0)
    {
        transmitted_light += specular_transmissive_light(
            view,
            features.transmission,
            in.world_position,
            in.frag_coord.xyz,
            view_z,
            in.N,
            in.V,
            F0,
            ior,
            thickness,
            perceptual_roughness,
            specular_transmissive_color,
            specular_transmitted_environment_light);

        if ((in.material.flags & STANDARD_MATERIAL_FLAGS_ATTENUATION_ENABLED_BIT) != 0u && in.material.attenuation_distance != 0.0)
        {
            // We reuse the `atmospheric_fog()` function here, as it's fundamentally equivalent to the attenuation
            // that takes place inside the material volume, and will allow us to eventually hook up subsurface
            // scattering more easily
            float3 transmittance = pow(in.material.attenuation_color.rgb, float3(thickness / in.material.attenuation_distance));
            transmitted_light *= transmittance;
        }
    }

    output_color = float4(view.exposure * (transmitted_light + direct_light + indirect_light) + emissive_light, output_color.a);
    return output_color;
}

// Bevy's alpha_discard: an opaque surface ignores its alpha, and a masked one is opaque at or over its cutoff and
// draws nothing under it. may_discard is Bevy's MAY_DISCARD shader def, a constant of each entry point.
public float4 alpha_discard(uint material_flags, float alpha_cutoff, float4 output_color, bool may_discard)
{
    float4 color = output_color;
    uint alpha_mode = material_flags & STANDARD_MATERIAL_FLAGS_ALPHA_MODE_RESERVED_BITS;
    if (alpha_mode == STANDARD_MATERIAL_FLAGS_ALPHA_MODE_OPAQUE)
    {
        // NOTE: If rendering as opaque, alpha should be ignored so set to 1.0
        color.a = 1.0;
    }
    else if (may_discard && alpha_mode == STANDARD_MATERIAL_FLAGS_ALPHA_MODE_MASK)
    {
        if (color.a >= alpha_cutoff)
        {
            // NOTE: If rendering as masked alpha and >= the cutoff, render as fully opaque
            color.a = 1.0;
        }
        else
        {
            // NOTE: output_color.a < in.material.alpha_cutoff should not be rendered
            discard;
        }
    }

    return color;
}

// Bevy's premultiply_alpha, for the blend that BlendModeOf in Passes.cs gives each alpha mode. Changes from the
// source: the alpha mode picks the branch at run time, and Blend premultiplies here, because it draws with the
// premultiplied blend that Premultiplied and Add share, not with Bevy's ALPHA_BLENDING: the colour is the same.
public float4 premultiply_alpha(uint standard_material_flags, float4 color)
{
    uint alpha_mode = standard_material_flags & STANDARD_MATERIAL_FLAGS_ALPHA_MODE_RESERVED_BITS;
    // For `BlendState::PREMULTIPLIED_ALPHA_BLENDING` the blend function is:
    //
    //     result = 1 * src_color + (1 - src_alpha) * dst_color
    if (alpha_mode == STANDARD_MATERIAL_FLAGS_ALPHA_MODE_ADD)
    {
        // Here, we premultiply `src_color` by `src_alpha`, and replace `src_alpha` with 0.0:
        //
        //     result = src_alpha * src_color + 1 * dst_color
        //
        // Which is the blend operation for additive blending
        return float4(color.rgb * color.a, 0.0);
    }
    if (alpha_mode == STANDARD_MATERIAL_FLAGS_ALPHA_MODE_BLEND)
    {
        // ALPHA_BLENDING's src_alpha * src_color, as the premultiplied blend takes it.
        return float4(color.rgb * color.a, color.a);
    }
    if (alpha_mode == STANDARD_MATERIAL_FLAGS_ALPHA_MODE_MULTIPLY)
    {
        // `Multiply` uses its own `BlendState`, but we still need to premultiply here in the shader so that we get
        // correct results as we tweak the alpha channel. The blend function is:
        //
        //     result = dst_color * src_color + (1 - src_alpha) * dst_color
        //
        // We premultiply `src_color` by `src_alpha`, and end up with:
        //
        //     result = src_alpha * (src_color * dst_color) + (1 - src_alpha) * dst_color
        //
        // Which is the blend operation for multiplicative blending with arbitrary mixing controlled by the source
        // alpha channel
        return float4(color.rgb * color.a, color.a);
    }
    // Here, we don't do anything, so that we get premultiplied alpha blending. (As expected)
    return color;
}
