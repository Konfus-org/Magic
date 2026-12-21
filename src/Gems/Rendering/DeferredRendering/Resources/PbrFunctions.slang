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
// - Where the point does not see the sky, the sky's specular light gives way to the room light fill.
//   Where the box of a reflection probe holds the point, the specular light gives way to the probe's
//   (get_probe_specular).
// - The view, the lights and the features are passed in, as Magic reads them from the heap.
module "DeferredRendering/PbrFunctions";
import Magic.Core.Heap;
import Magic.Core.Math;
import Magic.Core.Pass;
import Magic.Surface.MaterialSurface;
import Magic.View.View;
import DeferredRendering.Lights;
import DeferredRendering.PbrLighting;
import DeferredRendering.EnvironmentLight;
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
    // The mean light of the view's picture in the frame before, in nits: texel 0 of its top half, texel 1 of its
    // bottom half (RoomLight.slang). Id 0 while it holds none.
    public TextureRef room_light;
    // The reflection probes of the view: the heap id of its GpuReflectionProbes, 0 for none.
    public uint reflection_probes;
}

// The twin of GpuReflectionProbe in ReflectionProbes.cs: a probe's place, boxes and light.
public struct GpuReflectionProbe
{
    // The point that the cube was drawn from.
    public float3 centre;
    // The constants of the probe's filtered light (EnvironmentLight.slang).
    public uint environment;
    // The turn of the probe's boxes in the world, as a quaternion.
    public float4 rotation;
    // Half the metres of the box that the probe lights, along each of its axes.
    public float3 half_size;
    // The part of the box, along each axis, over which the probe's light fades to none at the faces (Bevy's falloff).
    public float3 falloff;
    // Half the metres of the box that a reflection shows the cube on (Bevy's parallax_correction_bounds).
    public float3 reflected_half_size;
}

// The twin of GpuReflectionProbes.MaxCount in ReflectionProbes.cs: the rows of a view's GpuReflectionProbes, nearest
// the camera first. The first probe whose environment is 0 ends the list.
static const uint MAX_REFLECTION_PROBES = 8u;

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
// that a camera's light meter is set to. Source: Wikipedia, "Gray card", the 18 % reflectance of the card
// (https://en.wikipedia.org/wiki/Gray_card).
static const float MEAN_ALBEDO = 0.18;

// Bevy's FLOAT_MAX, which takes the place of infinity for a time that is ruled out: the largest 32-bit float, with the
// digits that the compiler takes as one.
static const float FLOAT_MAX = 3.4028234e+38;

// Bevy's light_probe_iterator_next of crates/bevy_pbr/src/light_probe.wesl (v0.20.1, MIT or Apache-2.0, used under
// MIT), the part that gives a probe's weight at a point: 1 inside the probe's box, with a linear ramp to 0 at each
// face over the falloff part of the box's size. A weight of 0 is a point that the probe does not light.
//
// Changes from the source:
// - Bevy's light probe space is a cube of 1 by 1 by 1 that a matrix scales to the probe. Here the probe has its
//   centre, its rotation and its half size in metres, and they take the point into that cube.
float get_probe_weight(GpuReflectionProbe probe, float3 world_position)
{
    float4 light_from_world = float4(-probe.rotation.xyz, probe.rotation.w);
    float3 probe_space_pos =
        quat_rotate(light_from_world, world_position - probe.centre) / (2.0 * probe.half_size);
    // Avoid division by zero.
    float3 falloff = max(probe.falloff, float3(0.0001));
    // Calculate the per-axis weight by doing a linear ramp from 0.0 at the inside of the falloff region to 1.0 at the
    // outside of the falloff region.
    float3 axis_weights = saturate((1.0 - 2.0 * abs(probe_space_pos)) / (2.0 * falloff));
    // The actual weight is the minimum of all the per-axis weights.
    return min(min(axis_weights.x, axis_weights.y), axis_weights.z);
}

// Bevy's compute_cubemap_sample_dir of crates/bevy_pbr/src/light_probe/environment_map.wesl (v0.20.1, MIT or
// Apache-2.0, used under MIT), its parallax-corrected branch: the direction in which to read a probe's cube for the
// reflection world_ray_direction from world_ray_origin. The reflection meets the probe's box, and the cube is read
// towards that point, so a smooth surface shows the faces of the box in their place.
//
// Changes from the source:
// - Bevy's light probe space is a cube of 1 by 1 by 1 that a matrix scales to the probe, with the bounds as a part of
//   it. Here the space is in metres: the probe's centre and rotation take the place of light_from_world, and
//   reflected_half_size is the bounds.
// - Magic draws the cube along the world's axes, not the probe's, so the direction turns back into the world. Bevy's
//   view_rotation and its negated z are left out, as in EnvironmentLight.slang.
//
// The direction is not a unit vector: its length is the metres from the probe's centre to the point on the box.
float3 compute_cubemap_sample_dir(float3 world_ray_origin, float3 world_ray_direction, GpuReflectionProbe probe)
{
    // Compute the direction of the ray bouncing off the surface, in light probe space.
    float4 light_from_world = float4(-probe.rotation.xyz, probe.rotation.w);
    float3 ray_origin = quat_rotate(light_from_world, world_ray_origin - probe.centre);
    float3 ray_direction = quat_rotate(light_from_world, world_ray_direction);

    // Solve for the intersection of that ray with each side of the box.
    float3 t0 = (-probe.reflected_half_size - ray_origin) / ray_direction;
    float3 t1 = (probe.reflected_half_size - ray_origin) / ray_direction;

    // We're shooting the rays forward, so we need to rule out negative time values. So, if t is negative, make it a
    // large value so that we won't choose it below.
    t0 = select(t0 >= float3(0.0), t0, float3(FLOAT_MAX));
    t1 = select(t1 >= float3(0.0), t1, float3(FLOAT_MAX));

    // Choose the minimum valid time value to find the intersection of the first box face.
    float3 t_min = min(t0, t1);
    float t = min(min(t_min.x, t_min.y), t_min.z);

    // Compute the sample direction.
    return quat_rotate(probe.rotation, ray_origin + ray_direction * t);
}

// The specular light of the reflection probes whose boxes hold P, over `behind`, the specular light that a surface
// takes where no probe reaches. A probe gives no diffuse light: it informs reflections only. Each probe has the weight
// of get_probe_weight. The sum is that of compute_radiances of Bevy's light_probe/environment_map.wesl (v0.20.1):
// where the weights of the probes sum to more than 1, they are scaled to 1; what they leave of 1 goes to `behind`,
// which takes the place of Bevy's environment map of the view.
//
// The map is read in the direction of compute_cubemap_sample_dir, moved towards R by the roughness: Listing F.2 of
// Lagarde and de Rousiers, "Moving Frostbite to Physically Based Rendering 3.0" (SIGGRAPH 2014 course notes, Appendix
// F, "Local light probe evaluation"), the line `localR = lerp(localR, MainR, linearRoughness)`. Section 4.9.3 gives
// the reason: the cube is filtered from the probe's centre, so the corrected direction makes sharp steps on a rough
// surface. As in the listing, the corrected direction has its length in metres in the lerp, and R is a unit vector.
// The distance based roughness of the same listing is not taken.
float3 get_probe_specular(uint id, LightingInput input, float3 irradiance_N, float3 behind)
{
    // Each probe is read as a row on its own, so the compiler keeps no array of the probes.
    ArrayRef<GpuReflectionProbe> probes = { id };
    float3 P = input.P;
    float3 R = input.layers[LAYER_BASE].R;
    float3 specular = float3(0.0);
    float total = 0.0;
    for (uint i = 0u; i < MAX_REFLECTION_PROBES; i++)
    {
        GpuReflectionProbe probe = probes[i];
        if (probe.environment == 0u)
            break;

        float weight = get_probe_weight(probe, P);
        if (weight == 0.0)
            continue;

        LightingInput corrected = input;
        float3 local_R = compute_cubemap_sample_dir(P, R, probe);
        // Limit artifacts introduce with high roughness
        local_R = lerp(local_R, R, input.layers[LAYER_BASE].perceptual_roughness);
        corrected.layers[LAYER_BASE].R = normalize(local_R);
        EnvironmentMapRef environment = { probe.environment };
        specular += environment_map_light(environment, corrected, irradiance_N).specular * weight;
        total += weight;
    }

    if (total > 1.0)
        return specular / total;

    return specular + behind * (1.0 - total);
}

// The light that a point or spot light gives a white surface around a point, as point_light gives it with a normal
// towards the light and Burley's 1 / pi, half of it for the surfaces that face away: what the room light fill takes of
// the lamp there.
float3 get_fill_lamp(GpuLight light, float3 P)
{
    float3 to_light = light.position_radius.xyz - P;
    float distance_square = max(dot(to_light, to_light), 0.0001);
    return light.color_inverse_square_range.rgb
        * getDistanceAttenuation(distance_square, light.color_inverse_square_range.w) * 0.5 / Pi;
}

// The ambient light and its floor at a point, in nits for each channel.
public struct Ambient
{
    public float3 color;
    public float3 floor;
}

// The ProbeWeight debug view: the part of a fragment's specular light that the reflection probes give, from 0 to 1,
// which is the sum of the weights of get_probe_specular.
public float get_probe_weight(LightingFeatures features, PbrInput in)
{
    if (features.reflection_probes == 0u)
        return 0.0;

    ArrayRef<GpuReflectionProbe> probes = { features.reflection_probes };
    float total = 0.0;
    for (uint i = 0u; i < MAX_REFLECTION_PROBES; i++)
    {
        GpuReflectionProbe probe = probes[i];
        if (probe.environment == 0u)
            break;

        total += get_probe_weight(probe, in.world_position.xyz);
    }

    return saturate(total);
}

// The ambient light at a fragment, and its floor: the world's ambiance, moved towards those of its images by their
// weight.
public Ambient get_ambient(GpuLights lights, LightingFeatures features, PbrInput in)
{
    uint2 texel = uint2(in.frag_coord.xy);
    float4 light = features.ambient_light.Load(texel, in.layer);
    float4 image_floor = features.ambient_floor.Load(texel, in.layer);
    Ambient ambient;
    ambient.color = lerp(lights.ambiance.GetLight(), light.rgb, light.a);
    ambient.floor = lerp(lights.ambiance.GetFloor(lights.illuminance), image_floor.rgb, image_floor.a);
    return ambient;
}

// The part of the sky's light that reaches the surface of a fragment, from the image of its layer: of the diffuse
// light, of the specular light, and of the light that the surface lets through.
public float3 get_environment_visibility(LightingFeatures features, PbrInput in)
{
    return features.environment_visibility.Load(uint2(in.frag_coord.xy), in.layer).rgb;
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
    float3 irradiance_N = normalize(in.N + in.bent_normal);
    EnvironmentMapLight environment_light = environment_map_light(features.environment, lighting_input, irradiance_N);
    float3 environment_visibility = get_environment_visibility(features, in);
    environment_light.diffuse *= environment_visibility.r;
    light += environment_light.diffuse * in.diffuse_occlusion;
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

    // The light of the point and spot lights around the point, with and without their shadows, which darkens the room
    // light fill in the shadow of a lamp.
    float3 lamps = float3(0.0);
    float3 lamps_shadowed = float3(0.0);

    // Point lights, then spot lights (direct)
    for (uint i = clusterable_object_index_ranges.first_point_light_index_offset;
         i < clusterable_object_index_ranges.first_rect_light_index_offset;
         i = i + 1u)
    {
        uint light_id = lights.get_clusterable_object_id(i);
        GpuLight light = lights.clustered_lights[light_id];

        uint channel = takes_shadow_channel(light, in.world_position.xyz) ? shadow_channel++ : LOCAL_SHADOW_CHANNELS;
        float shadow = channel < LOCAL_SHADOW_CHANNELS ? local_shadows[channel] : 1.0;
        float3 lamp = get_fill_lamp(light, in.world_position.xyz);
        lamps += lamp;
        lamps_shadowed += lamp * shadow;
        float3 light_contrib;
        if (i < clusterable_object_index_ranges.first_spot_light_index_offset)
            light_contrib = point_light(light, lighting_input, true);
        else
            light_contrib = spot_light(light, lighting_input, true);
        if (!any(light_contrib > 0.0))
            continue;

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

    // The directional light (direct): the world has one at most (MAX_DIRECTIONAL_LIGHTS). Its shadow, of its map, is
    // the DirectionalVisibility image.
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
        // (CascadedShadows/SunShadows.slang).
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
    float3 irradiance_N = normalize(in.N + in.bent_normal);
    EnvironmentMapLight environment_light = environment_map_light(features.environment, lighting_input, irradiance_N);
    float3 environment_visibility = get_environment_visibility(features, in);

    Ambient ambient = get_ambient(lights, features, in);
    float3 specular_ambient = EnvBRDFApprox(F0, F_ab);
    float ambient_specular_occlusion = saturate(dot(F0, float3(50.0 * 0.33)));

    // Magic: the room light fill. Where the point does not see the sky, a smooth surface reflects the room in place of
    // the sky: the mean light of what the view showed in the frame before, of its top half above the horizon and of
    // its bottom half below it. So a smooth surface in a closed room shows the colour and the brightness of the room.
    // The room is two half spheres of even light, and the fill is their mean over a cosine lobe round R: the upper half
    // sphere has the part (1 + R.y) / 2 of it, the view factor from a plane tilted from the ground to the sky of the
    // isotropic sky model (Liu and Jordan, 1963). Before the first measure, the room is the ambient floor on a surface
    // of a mean colour. Bevy leaves the specular part to its SSR shader; here every surface takes it.
    float3 room = ambient.floor * MEAN_ALBEDO;
    if (features.room_light.id != 0u)
    {
        float3 room_above = features.room_light.Load(uint2(0u, 0u), 0u).rgb;
        float3 room_below = features.room_light.Load(uint2(1u, 0u), 0u).rgb;
        room = lerp(room_below, room_above, 0.5 + 0.5 * R.y);
    }
    // A shadow of a lamp darkens the room light by the lamp's part of the light around the point, on a surface of a
    // mean colour. So a smooth surface shows the shadow that a lamp casts on it, as a rough one does.
    float3 lit = room + lamps * MEAN_ALBEDO;
    room *= (room + lamps_shadowed * MEAN_ALBEDO) / max(lit, float3(0.0001));
    float3 fill = specular_ambient * ambient_specular_occlusion * room;
    EnvironmentMapLight environment;
    environment.diffuse = environment_light.diffuse * environment_visibility.r;
    environment.specular = lerp(fill, environment_light.specular, environment_visibility.g);
    // Magic: where a reflection probe reaches and sees the surface, the probe's specular light, which holds what covers
    // the sky, so the sky's visibility does not dim it.
    if (features.reflection_probes != 0u)
        environment.specular = get_probe_specular(features.reflection_probes, lighting_input, irradiance_N,
            environment.specular);
    indirect_diffuse += environment.diffuse * diffuse_occlusion;
    indirect_light += environment.specular * specular_occlusion;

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
        // Magic: the sky light that reaches the back of a leaf goes through the same crown as the light that reaches
        // its front, so it takes the same diffuse occlusion as the reflected sky light. Bevy leaves it unoccluded.
        transmitted_light += transmitted_environment_light.diffuse * diffuse_transmissive_color
            * environment_visibility.b * diffuse_occlusion;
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
