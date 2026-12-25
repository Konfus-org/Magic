// The reflection probes of a view: the weight of each probe at a point, and the specular light that the probes give
// there. Ports of Bevy's crates/bevy_pbr/src/light_probe.wesl and
// crates/bevy_pbr/src/light_probe/environment_map.wesl, Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md). Each
// function names its part of the source and gives the reason of its changes.
//
// Changes from the source:
// - A probe has its centre, its rotation and its half sizes in metres, where Bevy has a matrix that scales a cube of
//   1 by 1 by 1 to the probe.
// - A cube is drawn along the world's axes, not the probe's, so compute_cubemap_sample_dir turns the direction back
//   into the world. Bevy's view_rotation and its negated z are left out.
// - A probe gives specular light only. What the weights of the probes leave of 1 goes to the specular light that the
//   caller passes, where Bevy reads the environment map of the view.
// - get_probe_specular moves the corrected direction towards the reflection by the roughness (Listing F.2 of Lagarde
//   and de Rousiers, "Moving Frostbite to Physically Based Rendering 3.0", 2014).
module "DeferredRendering/ReflectionProbes";
import Magic.Core.Heap;
import Magic.Core.Math;
import DeferredRendering.PbrLighting;
import DeferredRendering.EnvironmentLight;

// The twin of GpuReflectionProbe in ReflectionProbes.cs: a probe's place, boxes and light.
public struct GpuReflectionProbe
{
    // The point that the cube was drawn from.
    public float3 center;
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
public float get_probe_weight(GpuReflectionProbe probe, float3 world_position)
{
    float4 light_from_world = float4(-probe.rotation.xyz, probe.rotation.w);
    float3 probe_space_pos =
        quat_rotate(light_from_world, world_position - probe.center) / (2.0 * probe.half_size);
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
    float3 ray_origin = quat_rotate(light_from_world, world_ray_origin - probe.center);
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
public float3 get_probe_specular(uint id, LightingInput input, float3 irradiance_N, float3 behind)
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

// The ProbeWeight debug view: the part of the specular light at a point that the reflection probes give, from 0 to 1,
// which is the sum of the weights of get_probe_specular. id is the heap id of the view's GpuReflectionProbes, 0 for
// none.
public float get_probe_weight(uint id, float3 world_position)
{
    if (id == 0u)
        return 0.0;

    ArrayRef<GpuReflectionProbe> probes = { id };
    float total = 0.0;
    for (uint i = 0u; i < MAX_REFLECTION_PROBES; i++)
    {
        GpuReflectionProbe probe = probes[i];
        if (probe.environment == 0u)
            break;

        total += get_probe_weight(probe, world_position);
    }

    return saturate(total);
}
