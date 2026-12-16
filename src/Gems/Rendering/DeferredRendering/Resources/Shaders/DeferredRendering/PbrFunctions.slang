// The lighting of a standard surface by every light and the sky: a port of apply_pbr_lighting
// and its helpers of Bevy's crates/bevy_pbr/src/render/pbr_functions.wesl, and of ambient_light of
// crates/bevy_pbr/src/render/pbr_ambient.wesl, Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - Only the base layer, no lightmaps, contact shadows, irradiance volumes or fog, which Magic's materials and worlds
//   do not have.
// - The diffuse transmission lights the back of a surface by the directional light, the sky and the ambient light, not
//   by the point, spot and rect lights: the LocalLightVisibility image holds the shadows of those lights for the
//   front alone. Its second
//   lobe moves back along the normal of the normal map, as the G-buffer holds no other. The light of the sky through it
//   is scaled by the part that the EnvironmentVisibility image lets through.
// - A rect light takes its shadow from the LocalLightVisibility image, as a point light does. Bevy's rect light has no
//   shadow, so this is Magic's own.
// - The sky's diffuse light is scaled by how much of the sky the point sees.
// - A gem's light of the reflections (ReflectionLight.cs) replaces the sky's specular light on smooth surfaces. The
//   sky occlusion does not dim it, as it holds what covers the sky. Each surface follows its reflection through the
//   distances of that light (ReflectionTrace.slang), and keeps the sky's light where the path is hidden.
// - The view, the lights and the features are passed in, as Magic reads them from the heap.
module "DeferredRendering/PbrFunctions";
import Core.Heap;
import Surface.MaterialSurface;
import View.View;
import DeferredRendering.Lights;
import DeferredRendering.PbrLighting;
import DeferredRendering.EnvironmentLight;
import DeferredRendering.ReflectionTrace;
import DeferredRendering.LightVisibility;
import DeferredRendering.Transmission;

// Bevy's PbrInput, without the fields of the features that are not ported.
public struct PbrInput
{
    public StandardMaterial material;
    public float3 diffuse_occlusion;
    public float specular_occlusion;
    public float4 frag_coord;
    public float4 world_position;
    // Normalized normal-mapped world normal used for lighting
    public float3 N;
    // Normalized view vector in world space, pointing from the fragment world position toward the view world position
    public float3 V;
    // The unit direction in the world along which the unoccluded ambient light comes in: N where nothing occludes.
    public float3 bent_normal;
    public bool is_orthographic;
    // The layer of the surface in the images of the shading: 0 for an opaque surface, then the transparency's layers.
    public uint layer;
}

// What the lighting reads beyond the surface: the gems' features and the transmission's background.
public struct LightingFeatures
{
    public EnvironmentMapRef environment;
    public TransmissionInputs transmission;
    // The part of the environment's light that reaches each surface (SurfaceImages.cs).
    public ImageRef environment_visibility;
    // The ambient light of each surface and its floor (the AmbientLight and AmbientFloor images, SurfaceImages.cs).
    public ImageRef ambient_light;
    public ImageRef ambient_floor;
    // The part of the directional light that reaches each surface, and the shadows of the shadowed point, spot and
    // rect lights (the DirectionalVisibility and LocalLightVisibility images, SurfaceImages.cs;
    // LightVisibility.slang).
    public ImageRef directional_visibility;
    public ImageRef local_light_visibility;
    // The ambient occlusion of each surface (the SurfaceOcclusion image, SurfaceImages.cs).
    public ImageRef surface_occlusion;
    // The light of the reflections of smooth surfaces, and the perceptual roughness at which it starts to fade into
    // the sky's and at which it is gone (ReflectionLight.cs).
    public EnvironmentMapRef reflections;
    // The distances to what that light shows, and the point that they are from (ReflectionTrace.slang).
    public TextureRef reflections_distances;
    public float3 reflections_centre;
    public float reflections_fade_roughness;
    public float reflections_max_roughness;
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

// The mean albedo of the surfaces of a world, for the light of a reflection that nothing knows: middle grey, the mean
// that a camera's light meter is set to.
static const float MEAN_ALBEDO = 0.18;

// The ambient light and its floor at a point, in nits for each channel.
public struct Ambient
{
    public float3 color;
    public float3 floor;
}

// The ambient light at a fragment, and its floor: the frame's, moved towards those of its images by their weight.
public Ambient get_ambient(GpuLights lights, LightingFeatures features, PbrInput in)
{
    uint2 texel = uint2(in.frag_coord.xy);
    float4 light = features.ambient_light.Load(texel, in.layer);
    float4 image_floor = features.ambient_floor.Load(texel, in.layer);
    Ambient ambient;
    ambient.color = lights.ambient_color.rgb * light.a + light.rgb;
    ambient.floor = lerp(lights.ambient_floor.rgb, image_floor.rgb, image_floor.a * (1.0 - lights.ambient_floor.a));
    return ambient;
}

// The part of the sky's light that reaches the surface of a fragment, from the image of its layer: of the diffuse
// light, of the specular light, and of the light that the surface lets through.
public float3 get_environment_visibility(LightingFeatures features, PbrInput in)
{
    return features.environment_visibility.Load(uint2(in.frag_coord.xy), in.layer).rgb;
}

// The part of the light of the reflections that reaches the surface of a fragment: what the screen-space reflections
// leave of it, which the sky occlusion does not dim (the alpha of the EnvironmentVisibility image).
float get_reflections_visibility(LightingFeatures features, PbrInput in)
{
    return features.environment_visibility.Load(uint2(in.frag_coord.xy), in.layer).a;
}

// The weight of the light of the reflections at a perceptual roughness: 1 up to the roughness at which it starts to
// fade, 0 from the roughness at which it is gone, and 0 when no gem makes it.
float get_reflections_weight(LightingFeatures features, float perceptual_roughness)
{
    if (features.reflections.id == 0u)
        return 0.0;

    float fade = features.reflections_max_roughness - features.reflections_fade_roughness;
    if (fade <= 0.0)
        return step(perceptual_roughness, features.reflections_max_roughness);

    return saturate((features.reflections_max_roughness - perceptual_roughness) / fade);
}

// The specular light of the reflections that a surface takes from a source, times the source's weight.
float3 get_reflected_light(LightingFeatures features, LightingInput input, ReflectionSource source)
{
    if (source.weight <= 0.0)
        return float3(0.0);

    // The light is filtered for the cone of a reflection at its centre. The cone from the surface is as wide at what it
    // meets as one from the centre whose angle is smaller by the ratio of the distances. The angle goes by the square
    // of the perceptual roughness. Lagarde and de Rousiers 2014, "Moving Frostbite to Physically Based Rendering 3.0",
    // 4.9.5, scales the roughness by the same ratio.
    LightingInput source_input = input;
    source_input.layers[LAYER_BASE].N = source.direction;
    source_input.layers[LAYER_BASE].R = source.direction;
    source_input.layers[LAYER_BASE].perceptual_roughness *= FILTER_ROUGHNESS_SCALE * sqrt(source.distance_ratio);
    return environment_map_light(features.reflections, source_input, source.direction).specular * source.weight;
}

// What a white diffuse surface reflects at a fragment of the light that reaches it indirectly: the indirect diffuse
// terms of apply_pbr_lighting with a diffuse colour of 1, which the IndirectDiffuse debug view shows.
public float3 indirect_diffuse_light(GpuView view, GpuLights lights, LightingFeatures features, PbrInput in)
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
    EnvironmentMapLight environment_light = environment_map_light(features.environment, lighting_input, normalize(in.N + in.bent_normal));
    float3 environment_visibility = get_environment_visibility(features, in);
    light += environment_light.diffuse * in.diffuse_occlusion * environment_visibility.r;
    Ambient ambient = get_ambient(lights, features, in);
    light += EnvBRDFApprox(white, F_AB(1.0, NdotV)) * ambient.color * in.diffuse_occlusion;
    light = max(light, ambient.floor * in.diffuse_occlusion);
    return light * view.exposure;
}

public float4 apply_pbr_lighting(GpuView view, GpuLights lights, LightingFeatures features, PbrInput in)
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

    // Neubelt and Pettineo 2013, "Crafting a Next-gen Material Pipeline for The Order: 1886"
    float NdotV = max(dot(in.N, in.V), 0.0001);
    float3 R = reflect(-in.V, in.N);

    // Diffuse strength is inversely related to metallicity, specular and diffuse transmission
    float3 diffuse_color = output_color.rgb * (1.0 - metallic) * (1.0 - specular_transmission) * (1.0 - diffuse_transmission);

    // Diffuse transmissive strength is inversely related to metallicity and specular transmission, but directly related to diffuse transmission
    float3 diffuse_transmissive_color = output_color.rgb * (1.0 - metallic) * (1.0 - specular_transmission) * diffuse_transmission;

    // Calculate the world position of the second Lambertian lobe used for diffuse transmission, by subtracting material thickness
    float4 diffuse_transmissive_lobe_world_position = in.world_position - float4(in.N, 0.0) * thickness;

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

    // And do the same for transmissive if we need to.
    LightingInput transmissive_lighting_input;
    transmissive_lighting_input.layers[LAYER_BASE].NdotV = 1.0;
    transmissive_lighting_input.layers[LAYER_BASE].N = -in.N;
    transmissive_lighting_input.layers[LAYER_BASE].R = float3(0.0);
    transmissive_lighting_input.layers[LAYER_BASE].perceptual_roughness = 1.0;
    transmissive_lighting_input.layers[LAYER_BASE].roughness = 1.0;
    transmissive_lighting_input.P = diffuse_transmissive_lobe_world_position.xyz;
    transmissive_lighting_input.V = -in.V;
    transmissive_lighting_input.diffuse_color = diffuse_transmissive_color;
    transmissive_lighting_input.metallic = 0.0;
    transmissive_lighting_input.F0_dielectric = float3(0.0);
    transmissive_lighting_input.F0_metallic = float3(0.0);
    transmissive_lighting_input.F_ab = float2(0.1);

    float view_z = view.position_world_to_view(in.world_position.xyz).z;
    uint cluster_index = lights.view_fragment_cluster_index(in.frag_coord.xy, view.viewport, view_z, in.is_orthographic);
    ClusterableObjectIndexRanges clusterable_object_index_ranges = lights.unpack_clusterable_object_index_ranges(cluster_index);

    // The shadows of the LocalLightVisibility image: each shadowed point, spot or rect light whose range holds the
    // point takes the next channel of the mask (LightVisibility.slang), whether it lights the point or not.
    uint2 pixel = uint2(in.frag_coord.xy);
    float4 local_shadows = features.local_light_visibility.Load(pixel, in.layer);
    uint shadow_channel = 0u;

    // Point lights, then spot lights (direct)
    for (uint i = clusterable_object_index_ranges.first_point_light_index_offset;
         i < clusterable_object_index_ranges.first_rect_light_index_offset;
         i = i + 1u)
    {
        uint light_id = lights.get_clusterable_object_id(i);
        GpuLight light = lights.clustered_lights[light_id];

        uint channel = takes_shadow_channel(light, in.world_position.xyz) ? shadow_channel++ : LOCAL_SHADOW_CHANNELS;
        float3 light_contrib;
        if (i < clusterable_object_index_ranges.first_spot_light_index_offset)
            light_contrib = point_light(light, lighting_input, true);
        else
            light_contrib = spot_light(light, lighting_input, true);
        if (!any(light_contrib > 0.0))
            continue;

        float shadow = channel < LOCAL_SHADOW_CHANNELS ? local_shadows[channel] : 1.0;
        direct_light += light_contrib * shadow;
    }

    // Rect lights (direct)
    for (uint i = clusterable_object_index_ranges.first_rect_light_index_offset;
         i < clusterable_object_index_ranges.first_reflection_probe_index_offset;
         i = i + 1u)
    {
        GpuLight row = lights.clustered_lights[lights.get_clusterable_object_id(i)];
        RectLight light = unpack_clustered_rect_light(row);
        bool enable_diffuse = true;

        // Magic: the shadow of the rect light, by the rule of the point and spot lights above. The rect lights come
        // after them in the world's lights, so the count of the channels runs on.
        uint channel = takes_shadow_channel(row, in.world_position.xyz) ? shadow_channel++ : LOCAL_SHADOW_CHANNELS;
        float3 light_contrib = rect_light(
            light, lighting_input, enable_diffuse, lights.area_light_luts, lights.area_light_luts_sampler);
        if (!any(light_contrib > 0.0))
            continue;

        float shadow = channel < LOCAL_SHADOW_CHANNELS ? local_shadows[channel] : 1.0;
        direct_light += light_contrib * shadow;
    }

    // The directional light (direct): the world has one at most (MAX_DIRECTIONAL_LIGHTS). Its shadow, of its map and
    // its contact shadows, is the DirectionalVisibility image.
    if (lights.n_directional_lights > 0u)
    {
        float directional_visibility = features.directional_visibility.Load(pixel, in.layer).r;
        float3 light_contrib = directional_light(lights.directional_lights[0], lighting_input, true);
        if (any(light_contrib > 0.0))
            direct_light += light_contrib * directional_visibility;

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
        // (ShadowMaps/SurfaceShadows.slang).
        if (diffuse_transmission > 0.0)
        {
            float3 transmitted_light_contrib = directional_light(lights.directional_lights[0], transmissive_lighting_input, true);
            transmitted_light += transmitted_light_contrib * directional_visibility;
        }
    }

    // Ambient light (indirect)
    float3 indirect_light = float3(0.0);

    // The diffuse part of the indirect light, which the ambient floor lifts.
    float3 indirect_diffuse = float3(0.0);

    // Environment map light (indirect)
    // The sky's diffuse light comes in along normalize(N + bent normal), as XeGTAO's sample's evaluateIBL reads it.
    EnvironmentMapLight environment_light = environment_map_light(features.environment, lighting_input, normalize(in.N + in.bent_normal));
    float3 environment_visibility = get_environment_visibility(features, in);

    indirect_diffuse += environment_light.diffuse * diffuse_occlusion * environment_visibility.r;
    // Magic: Bevy leaves the specular part to its SSR shader where the reflections cover the roughness. Here the
    // specular channel of the EnvironmentVisibility image holds what the reflections leave of the sky, so the light
    // adds it for every surface.
    float3 environment_specular = environment_light.specular * environment_visibility.g;

    Ambient ambient = get_ambient(lights, features, in);
    float3 specular_ambient = EnvBRDFApprox(F0, F_ab);
    float ambient_specular_occlusion = saturate(dot(F0, float3(50.0 * 0.33)));

    // Magic: on a smooth surface, the light of the reflections replaces the sky's specular light by its weight. The
    // ambient occlusion's specular occlusion dims both: the reflections come from one point, so they do not hold the
    // contacts of each surface. It leaves a surface as smooth as a mirror as it is (SpecularAO_Cones).
    float reflections_weight = get_reflections_weight(features, perceptual_roughness);
    float reflections_visibility = get_reflections_visibility(features, in);
    if (reflections_weight > 0.0 && reflections_visibility > 0.0)
    {
        // Where the light does not know what the surface reflects, the surface keeps the sky's light, which the sky
        // occlusion dims. It is at least what the ambient floor leaves on a surface of a mean colour, so a smooth
        // surface in a closed room is not black.
        float3 floor_specular = specular_ambient * ambient_specular_occlusion * ambient.floor * MEAN_ALBEDO;
        float3 unknown_specular = max(environment_specular, floor_specular * reflections_visibility);

        float3 direction = normalize(radiance_sample_direction(in.N, R, roughness));
        float3 reflections_specular = float3(0.0);
        uint paths = in.layer == 0u ? SOLID_PATHS : LAYER_PATHS;
        for (uint i = 0u; i < paths; i++)
        {
            ReflectionPath path = TraceReflection(
                features.reflections_distances,
                features.reflections_centre,
                in.world_position.xyz,
                in.N,
                direction,
                roughness,
                in.frag_coord.xy,
                view.frame_count * paths + i);
            float3 known_specular = get_reflected_light(features, lighting_input, path.met)
                + get_reflected_light(features, lighting_input, path.beside);
            reflections_specular += known_specular * reflections_visibility
                + unknown_specular * (1.0 - path.met.weight - path.beside.weight);
        }

        environment_specular = lerp(environment_specular, reflections_specular / float(paths), reflections_weight);
    }

    indirect_light += environment_specular * specular_occlusion;

    // Ambient light: Bevy's ambient_light, which it adds to the environment map light. Unlike Bevy's, it keeps its
    // diffuse part apart, which the ambient floor counts. No real world material has specular values under 0.02, so
    // that range is a "pre-baked specular occlusion" that puts out the fresnel term, for artistic control.
    // See: https://google.github.io/filament/Filament.md.html#specularocclusion
    float3 diffuse_ambient = EnvBRDFApprox(diffuse_color, F_AB(1.0, NdotV));
    float3 ambient_diffuse = diffuse_ambient * ambient.color * diffuse_occlusion;
    indirect_light += (diffuse_ambient + specular_ambient * ambient_specular_occlusion) * ambient.color * diffuse_occlusion;

    // NOTE: We use the diffuse transmissive color, the second Lambertian lobe's calculated
    // world position, inverted normal and view vectors, and the following simplified
    // values for a fully diffuse transmitted light contribution approximation:
    //
    // perceptual_roughness = 1.0;
    // NdotV = 1.0;
    // F0 = vec3<f32>(0.0)
    // diffuse_occlusion = vec3<f32>(1.0)
    // Magic: ambient_light with F0 of 0 gives its diffuse part alone.
    transmitted_light += EnvBRDFApprox(diffuse_transmissive_color, F_AB(1.0, 1.0)) * ambient.color;

    // The ambient floor: the diffuse indirect light, with the ambient light's diffuse part, is at least the diffuse
    // colour times the floor's light. As the Source engine's env_ambient_light, it lifts only what is darker than it.
    // The ambient occlusion dims the floor too, so corners and contacts show where the floor is all the light there is.
    // The sky occlusion does not: it would leave a closed room black.
    indirect_light += indirect_diffuse
        + max(diffuse_color * ambient.floor * diffuse_occlusion - indirect_diffuse - ambient_diffuse, float3(0.0));

    // we'll use the specular component of the transmitted environment light in the call to
    // `specular_transmissive_light()` below
    float3 specular_transmitted_environment_light = float3(0.0);
    if (specular_transmission > 0.0 || diffuse_transmission > 0.0)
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

        EnvironmentMapLight transmitted_environment_light = environment_map_light(features.environment, transmissive_environment_light_input, -in.N);
        transmitted_light += transmitted_environment_light.diffuse * diffuse_transmissive_color * environment_visibility.b;
        specular_transmitted_environment_light = transmitted_environment_light.specular * specular_transmissive_color * environment_visibility.b;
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

// Bevy's premultiply_alpha: the colour of each alpha mode, ready for a premultiplied blend. Changes from the source:
// the alpha mode picks the branch at run time, and Blend premultiplies here, because the renderer blends it as it
// blends Premultiplied and Add, not with Bevy's ALPHA_BLENDING: the colour is the same.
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
