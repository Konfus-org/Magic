// The filters that read a 2D shadow map, which the shadow gems share: a port of the 2D filters of Bevy's
// crates/bevy_pbr/src/render/shadow_sampling.wesl, Bevy v0.20.1, MIT or Apache-2.0, used under MIT
// (THIRD-PARTY-NOTICES.md). Bevy's interleaved_gradient_noise and the taps of its spiral (SpiralOffsets) are in
// Core/Noise.slang.
//
// Changes from the source:
// - Magic has no comparison samplers. The hardware 2x2 comparison of textureSampleCompare is a manual 2x2 gather
//   (GatherRed) with Bevy's GreaterEqual test and the bilinear weights: sample_shadow_map_hardware.
// - Only Bevy's default filter, ShadowFilteringMethod::Gaussian, is ported: Castano '13. PCSS takes the path of
//   SHADOW_FILTER_METHOD_TEMPORAL: the noise of random_rotation_matrix turns with the frame count, and the temporal
//   anti-aliasing takes the mean of the frames. The hardware 2x2 filter is not ported, so its parameters are gone.
// - The maps and the sampler are passed in, as Magic reads them from the heap, and the loops over the 8 samples are
//   loops, not 8 written-out lines.
module "DeferredRendering/ShadowSampling";
import Magic.Core.Noise;
import Magic.Core.Math;
import Magic.Core.Heap;

// These are the standard MSAA sample point positions from D3D. They were chosen
// to get a reasonable distribution that's not too regular.
//
// https://learn.microsoft.com/en-us/windows/win32/api/d3d11/ne-d3d11-d3d11_standard_multisample_quality_levels?redirectedfrom=MSDN
public static const float2 D3D_SAMPLE_POINT_POSITIONS[8] = {
    float2(0.125, -0.375),
    float2(-0.125, 0.375),
    float2(0.625, 0.125),
    float2(-0.375, -0.625),
    float2(-0.625, 0.625),
    float2(-0.875, -0.125),
    float2(0.375, 0.875),
    float2(0.875, -0.875),
};

// And these are the coefficients corresponding to the probability distribution
// function of a 2D Gaussian lobe with zero mean and the identity covariance
// matrix at those points.
public static const float D3D_SAMPLE_POINT_COEFFS[8] = {
    0.157112,
    0.157112,
    0.138651,
    0.130251,
    0.114946,
    0.114946,
    0.107982,
    0.079001,
};

/// Do the lookup, using 2x2 PCF and comparison
public float sample_shadow_map_hardware(
    TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth)
{
    // The texels that a bilinear sample at light_local weighs, each lit where the depth is as near as it or nearer:
    // Bevy's GreaterEqual comparison, as depth is reversed.
    float2 texel = light_local * float2(shadow_map.GetSize(0u)) - 0.5;
    float2 weight = frac(texel);
    float4 lit = step(shadow_map.GatherRed(shadow_sampler, light_local), float4(depth));
    return lerp(lerp(lit.w, lit.z, weight.x), lerp(lit.x, lit.y, weight.x), weight.y);
}

/// Does a single sample of the blocker search, a part of the PCSS algorithm.
/// This is the variant used for directional lights.
public float2 search_for_blockers_in_shadow_map_hardware(
    TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth)
{
    float sampled_depth = shadow_map.SampleLevel(shadow_sampler, light_local, 0.0).r;
    return sampled_depth >= depth ? float2(sampled_depth, 1.0) : float2(0.0);
}

/// https://web.archive.org/web/20230210095515/http://the-witness.net/news/2013/09/shadow-mapping-summary-part-1
float sample_shadow_map_castano_thirteen(
    TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth)
{
    float2 shadow_map_size = float2(shadow_map.GetSize(0u));
    float2 inv_shadow_map_size = 1.0 / shadow_map_size;

    float2 uv = light_local * shadow_map_size;
    float2 base_uv = floor(uv + 0.5);
    float s = (uv.x + 0.5 - base_uv.x);
    float t = (uv.y + 0.5 - base_uv.y);
    base_uv -= 0.5;
    base_uv *= inv_shadow_map_size;

    float uw0 = (4.0 - 3.0 * s);
    float uw1 = 7.0;
    float uw2 = (1.0 + 3.0 * s);

    float u0 = (3.0 - 2.0 * s) / uw0 - 2.0;
    float u1 = (3.0 + s) / uw1;
    float u2 = s / uw2 + 2.0;

    float vw0 = (4.0 - 3.0 * t);
    float vw1 = 7.0;
    float vw2 = (1.0 + 3.0 * t);

    float v0 = (3.0 - 2.0 * t) / vw0 - 2.0;
    float v1 = (3.0 + t) / vw1;
    float v2 = t / vw2 + 2.0;

    float sum = 0.0;

    sum += uw0 * vw0 * sample_shadow_map_hardware(
        shadow_map, shadow_sampler, base_uv + (float2(u0, v0) * inv_shadow_map_size), depth);
    sum += uw1 * vw0 * sample_shadow_map_hardware(
        shadow_map, shadow_sampler, base_uv + (float2(u1, v0) * inv_shadow_map_size), depth);
    sum += uw2 * vw0 * sample_shadow_map_hardware(
        shadow_map, shadow_sampler, base_uv + (float2(u2, v0) * inv_shadow_map_size), depth);

    sum += uw0 * vw1 * sample_shadow_map_hardware(
        shadow_map, shadow_sampler, base_uv + (float2(u0, v1) * inv_shadow_map_size), depth);
    sum += uw1 * vw1 * sample_shadow_map_hardware(
        shadow_map, shadow_sampler, base_uv + (float2(u1, v1) * inv_shadow_map_size), depth);
    sum += uw2 * vw1 * sample_shadow_map_hardware(
        shadow_map, shadow_sampler, base_uv + (float2(u2, v1) * inv_shadow_map_size), depth);

    sum += uw0 * vw2 * sample_shadow_map_hardware(
        shadow_map, shadow_sampler, base_uv + (float2(u0, v2) * inv_shadow_map_size), depth);
    sum += uw1 * vw2 * sample_shadow_map_hardware(
        shadow_map, shadow_sampler, base_uv + (float2(u1, v2) * inv_shadow_map_size), depth);
    sum += uw2 * vw2 * sample_shadow_map_hardware(
        shadow_map, shadow_sampler, base_uv + (float2(u2, v2) * inv_shadow_map_size), depth);

    return sum * (1.0 / 144.0);
}

float map(float min1, float max1, float min2, float max2, float value)
{
    return min2 + (value - min1) * (max2 - min2) / (max1 - min1);
}

/// Creates a random rotation matrix using interleaved gradient noise.
///
/// See: https://www.iryoku.com/next-generation-post-processing-in-call-of-duty-advanced-warfare/
public float2x2 random_rotation_matrix(float2 scale, uint frame)
{
    float random_angle = 2.0 * Pi * GetInterleavedGradientNoise(scale, frame);
    float2 m = float2(sin(random_angle), cos(random_angle));
    // Bevy's columns as rows: mul(v, matrix) is Bevy's matrix * v.
    return float2x2(m.y, -m.x, m.x, m.y);
}

/// Calculates the distance between spiral samples for the given texel size and
/// penumbra size. This is used for the Jimenez '14 (i.e. temporal) variant of
/// shadow sampling.
float2 calculate_uv_offset_scale_jimenez_fourteen(TextureRef shadow_map, float texel_size, float blur_size)
{
    float2 shadow_map_size = float2(shadow_map.GetSize(0u));

    // Empirically chosen fudge factor to make PCF look better across different CSM cascades
    float f = map(0.00390625, 0.022949219, 0.015, 0.035, texel_size);
    return f * blur_size / (texel_size * shadow_map_size);
}

float sample_shadow_map_jimenez_fourteen(
    TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth, float2 frag_coord_xy, uint frame,
    float texel_size, float blur_size)
{
    float2x2 rotation_matrix = random_rotation_matrix(frag_coord_xy, frame);
    float2 uv_offset_scale = calculate_uv_offset_scale_jimenez_fourteen(shadow_map, texel_size, blur_size);

    // https://www.iryoku.com/next-generation-post-processing-in-call-of-duty-advanced-warfare (slides 120-135)
    float sum = 0.0;
    [unroll]
    for (uint i = 0u; i < 8u; i++)
    {
        float2 sample_offset = mul(SpiralOffsets[i], rotation_matrix) * uv_offset_scale;
        sum += sample_shadow_map_hardware(shadow_map, shadow_sampler, light_local + sample_offset, depth);
    }
    return sum / 8.0;
}

/// Performs the blocker search portion of percentage-closer soft shadows (PCSS).
/// This is the variation used for directional lights.
///
/// We can't use Castano '13 here because that has a hard-wired fixed size, while
/// the PCSS algorithm requires a search size that varies based on the size of
/// the light. So we instead use the D3D sample point positions, spaced according
/// to the search size, to provide a sample pattern in a similar manner to the
/// cubemap sampling approach we use for PCF.
///
/// `search_size` is the size of the search region in texels.
float search_for_blockers_in_shadow_map(
    TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth, float texel_size,
    float search_size)
{
    float2 shadow_map_size = float2(shadow_map.GetSize(0u));
    float2 uv_offset_scale = search_size / (texel_size * shadow_map_size);

    float2 sum = float2(0.0);
    [unroll]
    for (uint i = 0u; i < 8u; i++)
    {
        float2 offset = D3D_SAMPLE_POINT_POSITIONS[i] * uv_offset_scale;
        sum += search_for_blockers_in_shadow_map_hardware(shadow_map, shadow_sampler, light_local + offset, depth);
    }

    if (sum.y == 0.0)
        return 0.0;
    return sum.x / sum.y;
}

// Bevy's SHADOW_FILTER_METHOD_GAUSSIAN, its default.
public float sample_shadow_map(TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth)
{
    return sample_shadow_map_castano_thirteen(shadow_map, shadow_sampler, light_local, depth);
}

/// Samples the shadow map for a directional light when percentage-closer soft
/// shadows are being used.
///
/// We first search for a *blocker*, which is the average depth value of any
/// shadow map samples that are adjacent to the sample we're considering. That
/// allows us to determine the penumbra size; a larger gap between the blocker
/// and the depth of this sample results in a wider penumbra. Finally, we sample
/// the shadow map the same way we do in PCF, using that penumbra width.
///
/// A good overview of the technique:
/// <https://medium.com/@varunm100/soft-shadows-for-mobile-ar-9e8da2e6f4ba>
public float sample_shadow_map_pcss(
    TextureRef shadow_map, SamplerRef shadow_sampler, float2 light_local, float depth, float2 frag_coord_xy, uint frame,
    float texel_size, float light_size)
{
    // Determine the average Z value of the closest blocker.
    float z_blocker = search_for_blockers_in_shadow_map(
        shadow_map, shadow_sampler, light_local, depth, texel_size, light_size);
    // Magic: no blocker found, so no shadow. The search gives 0 only then: a blocker's reversed depth is above 0.
    if (z_blocker == 0.0)
        return 1.0;
    // Don't let the blur size go below 0.5, or shadows will look unacceptably aliased.
    float blur_size = max((z_blocker - depth) * light_size / depth, 0.5);

    // FIXME: We can't use Castano '13 here because that has a hard-wired fixed
    // size. So we instead use Jimenez '14 unconditionally. In the non-temporal
    // variant this is unfortunately rather noisy. This may be improvable in the
    // future by generating a mip chain of the shadow map and using that to
    // provide better blurs.
    return sample_shadow_map_jimenez_fourteen(
        shadow_map, shadow_sampler, light_local, depth, frag_coord_xy, frame, texel_size, blur_size);
}
