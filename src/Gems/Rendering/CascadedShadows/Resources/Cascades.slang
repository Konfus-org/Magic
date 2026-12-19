// The shadow of the sun's cascades, which the pass of the sun's shadow fetches (CascadedShadows/SunShadows.slang): a
// port of the directional light of Bevy's crates/bevy_pbr/src/render/shadows.wesl, and of hsv_to_rgb of
// crates/bevy_render/src/color_operations.wesl, Bevy v0.20.1, MIT or Apache-2.0, used under MIT
// (THIRD-PARTY-NOTICES.md). The filter of a map is in DeferredRendering/ShadowSampling.slang.
//
// Changes from the source:
// - Magic has no texture arrays. So each cascade has a 2D depth texture of its own, and the constants hold the heap id
//   of each.
// - A view z is positive in front, where Bevy's is negative, so get_cascade_index and fetch_directional_shadow use z
//   where Bevy uses -z.
// - Bevy scales the light's shadow_normal_bias by sqrt(2) for the worst-case diagonal as it extracts the light.
//   Magic's light row holds the bias unscaled, so sample_directional_cascade applies that scale.
// - The cascades and the maps are passed in, as Magic reads them from the heap.
// - A depth of 0, the far plane, is outside a cascade.
// - In the overlap of two cascades, fetch_directional_shadow reads one cascade, which a dither picks with the blend
//   weight as its chance, where Bevy reads both and blends them. The temporal anti-aliasing takes the mean of the
//   frames, as for the dithered switches of the levels of detail, so the mean is Bevy's blend at half the reads.
module "CascadedShadows/Cascades";
import Magic.Core.Noise;
import Magic.Core.Math;
import Magic.Core.Heap;
import DeferredRendering.Lights;
import DeferredRendering.ShadowSampling;
import DeferredRendering.Culling.CullView;

// The most cascades of the directional light: Bevy's MAX_CASCADES_PER_LIGHT.
public static const uint MAX_CASCADES_PER_LIGHT = 4u;

// The proportion of overlap of each cascade with the cascade before it: Bevy's CascadeShadowConfig default. The fit
// of the cascades (SetupCascades) and the shading read it.
public static const float CASCADES_OVERLAP_PROPORTION = 0.2;

static const float SQRT_2 = 1.4142135623730951;

// The heap id of the constants of the cascades.
public struct CascadesRef
{
    public uint id;
}

// The twin of CascadeConstants in Constants.cs: what the pass of the sun's shadow reads of the cascades.
public struct CascadeConstants
{
    // The depth of each cascade of the directional light.
    public TextureRef cascades[MAX_CASCADES_PER_LIGHT];
    // Linear and clamped: the gathers of the comparisons.
    public SamplerRef sampler;
    // The rows of the sun's views, which replace the light's own: the rows fitted in this frame, then the rows that the
    // kept maps were drawn with, each with this frame's far bound in extra; none when fitted_count is 0.
    public ArrayRef<GpuCullView> fitted;
    public uint fitted_count;
}

CascadeConstants load_cascade_constants(CascadesRef cascades)
{
    BufferRef buffer = { cascades.id };
    return buffer.Load<CascadeConstants>(0u);
}

// The depth map of a cascade of the sun. It picks one item of the array that the shader holds by value, with a loop
// that is unrolled, so each index into the array is a constant. An index that is known only as the shader runs makes
// the compiler keep the whole array in memory for each pixel, which makes the shading slow.
TextureRef get_cascade_map(CascadeConstants constants, uint index)
{
    TextureRef map = constants.cascades[0];
    [unroll]
    for (uint i = 1u; i < MAX_CASCADES_PER_LIGHT; i++)
    {
        if (index == i)
            map = constants.cascades[i];
    }
    return map;
}

// Bevy's hsv_to_rgb of crates/bevy_render/src/color_operations.wesl.
float3 hsv_to_rgb(float3 hsv)
{
    float3 n = float3(5.0, 3.0, 1.0);
    float3 k = fmod(n + hsv.x / (Pi / 3.0), 6.0);
    return hsv.z - hsv.z * hsv.y * max(float3(0.0), min(k, min(4.0 - k, float3(1.0))));
}

// The part of the colour that the cascade view gives to the hue of the cascade.
public static const float CASCADE_OVERLAY_ALPHA = 0.95;

// Bevy's cascade_debug_visualization of crates/bevy_pbr/src/render/shadows.wesl: a hue for each cascade over the
// colour, the CascadedShadows.Cascades debug view.
public float3 cascade_debug_visualization(float3 output_color, CascadesRef cascades, float view_z)
{
    float overlay_alpha = CASCADE_OVERLAY_ALPHA;
    uint cascade_index = cascades.id == 0u ? 0u : get_cascade_index(load_cascade_constants(cascades), view_z);
    float3 cascade_color_hsv = float3(float(cascade_index) / float(MAX_CASCADES_PER_LIGHT + 1u) * Pi * 2.0, 1.0, 0.5);
    float3 cascade_color = hsv_to_rgb(cascade_color_hsv);
    return (1.0 - overlay_alpha) * output_color + overlay_alpha * cascade_color;
}

/// Converts from world space to the uv position in the light's shadow map.
///
/// The depth is stored in the return value's z coordinate. If the return value's
/// w coordinate is 0.0, then we landed outside the shadow map entirely.
float4 world_to_directional_light_local(GpuCullView cascade, float4 offset_position)
{
    float4 offset_position_clip = mul(offset_position, cascade.clip_from_world);
    if (offset_position_clip.w <= 0.0)
        return float4(0.0);
    float3 offset_position_ndc = offset_position_clip.xyz / offset_position_clip.w;
    // No shadow outside the orthographic projection volume
    // The far plane, at a depth of 0, is outside too.
    if (any(offset_position_ndc.xy < float2(-1.0)) || offset_position_ndc.z <= 0.0 || any(offset_position_ndc > float3(1.0)))
        return float4(0.0);

    // compute texture coordinates for shadow lookup, compensating for the Y-flip difference
    // between the NDC and texture coordinates
    float2 flip_correction = float2(0.5, -0.5);
    float2 light_local = offset_position_ndc.xy * flip_correction + float2(0.5, 0.5);

    float depth = offset_position_ndc.z;

    return float4(light_local, depth, 1.0);
}

float sample_directional_cascade(
    CascadeConstants constants, GpuDirectionalLight light, GpuCullView cascade, uint cascade_index, float4 frag_position,
    float3 surface_normal)
{
    // The normal bias is scaled to the texel size. Bevy's extraction scales it by sqrt(2) for the worst-case diagonal
    // offset.
    float3 normal_offset = light.shadow_normal_bias * SQRT_2 * cascade.texel_size * surface_normal.xyz;
    float3 depth_offset = light.shadow_depth_bias * light.direction_to_light.xyz;
    float4 offset_position = float4(frag_position.xyz + normal_offset + depth_offset, frag_position.w);

    float4 light_local = world_to_directional_light_local(cascade, offset_position);
    if (light_local.w == 0.0)
        return 1.0;

    TextureRef map = get_cascade_map(constants, cascade_index);
    return sample_shadow_map(map, constants.sampler, light_local.xy, light_local.z);
}

// The cascades of the sun that the gem fitted on the GPU in this frame: the depth range that they split is this
// frame's, so a sudden move of the camera finds no surface past the last cascade. None before its passes are ready.
uint get_cascade_count(CascadeConstants constants)
{
    return min(constants.fitted_count, MAX_CASCADES_PER_LIGHT);
}

uint get_cascade_index(CascadeConstants constants, float view_z)
{
    uint count = get_cascade_count(constants);
    for (uint i = 0u; i < count; i = i + 1u)
    {
        if (view_z < constants.fitted[i].extra)
            return i;
    }
    return count;
}

public float fetch_directional_shadow(
    CascadesRef cascades, GpuDirectionalLight light, float4 frag_position, float3 surface_normal, float view_z,
    float2 frag_coord_xy, uint frame)
{
    CascadeConstants constants = load_cascade_constants(cascades);
    uint count = get_cascade_count(constants);
    uint cascade_index = get_cascade_index(constants, view_z);
    if (cascade_index >= count)
        return 1.0;

    // In the overlap with the next cascade, a dither picks the next cascade, with the blend weight as its chance. The
    // noise takes the pixel's coordinates swapped, so that it does not follow the rotation of the shadow filter.
    uint next_cascade_index = cascade_index + 1u;
    if (next_cascade_index < count)
    {
        float this_far_bound = constants.fitted[cascade_index].extra;
        float next_near_bound = (1.0 - CASCADES_OVERLAP_PROPORTION) * this_far_bound;
        float weight = (view_z - next_near_bound) / (this_far_bound - next_near_bound);
        if (GetInterleavedGradientNoise(frag_coord_xy.yx, frame) < weight)
            cascade_index = next_cascade_index;
    }

    return sample_directional_cascade(
        constants, light, constants.fitted[cascade_index], cascade_index, frag_position, surface_normal);
}
