// The specular and diffuse filters of the sky's light: a port of
// crates/bevy_pbr/src/light_probe/environment_filter.wesl, with the helpers that it imports: hammersley_2d and
// sample_cosine_hemisphere of crates/bevy_pbr/src/render/utils.wesl, and ggx_vndf_pdf of
// crates/bevy_pbr/src/render/pbr_lighting.wesl. Bevy v0.20.1, MIT or Apache-2.0, used under MIT
// (THIRD-PARTY-NOTICES.md). The cube helpers, D_GGX, G_Smith, perceptualRoughnessToRoughness and sample_visible_ggx are
// the ports in DeferredRendering/EnvironmentLight.slang, DeferredRendering/CubeFaces.slang and
// DeferredRendering/PbrLighting.slang, Bevy's orthonormalize with its copysign is GetOrthonormalBasis of
// Core/Math.slang, and rand_f and rand_vec2f are those of Core/Noise.slang.
//
// Changes from the source:
// - Magic has no cube textures and no texture arrays. The input is the environment's six faces side by side in a 2D
//   texture with its mip chain, in the order and with the UVs of dir_to_cube_uv. sample_environment reads it as Bevy's
//   texture_2d_array with a linear sampler that clamps: in each of the two levels round the wanted level, it clamps
//   the UV to the centers of the face's edge texels and samples bilinearly, then it blends the two levels.
// - An output is six faces side by side, each with a border of one texel all round (EnvironmentLight.slang). Each
//   texel, the border's too, filters the light around its own direction, so the border holds the light just past the
//   face's edge and the shading samples across the edges with no seam.
// - Without the bluenoise_texture feature, Bevy's sample_noise draws its noise from rand_vec2f, as here. The blue noise
//   path is not ported, nor the noise_size_bits and the mip_level that the shader does not read.
// - The constants are rows of a buffer from the heap: the pass header holds the buffer in x and the row in y. A row
//   adds the heap ids of the input and the output and the sizes of their faces to Bevy's FilteringConstants.
// - A dispatch can filter some of the faces: the pass header holds the first in z, and the dispatch's z counts them,
//   so a gem can spread the filter over frames (EnvironmentFilter.cs).
// - A level with few texels has GenerateRadianceMapSplit, and the diffuse map GenerateIrradianceMap, which take the
//   same samples with a group for each texel and add the sums of its threads.
module "DeferredRendering/EnvironmentFilter";
import Magic.Core.Noise;
import Magic.Core.Math;
import Magic.Core.Heap;
import Magic.Core.Pass;
import DeferredRendering.PbrLighting;
import DeferredRendering.EnvironmentLight;
import DeferredRendering.CubeFaces;

// The twin of FilteringConstants in FilteringConstants.cs.
struct FilteringConstants
{
    uint sample_count;
    float roughness;
    // The environment: six faces side by side, with input_levels levels.
    TextureRef input_texture;
    // A linear sampler that clamps.
    SamplerRef input_sampler;
    // Texels along an edge of a face of level 0 of the input.
    uint input_face_size;
    uint input_levels;
    // The output: six bordered faces side by side, of output_face_size texels without the border.
    uint output_texture;
    uint output_face_size;
}

FilteringConstants LoadFilteringConstants()
{
    GpuConstants header = GetPassHeader();
    ArrayRef<FilteringConstants> rows = { header.x };
    return rows[header.y];
}

// The face of the input at `level`, sampled bilinearly with the UV clamped to the centers of its edge texels.
float4 sample_face(FilteringConstants constants, CubeUV cube_uv, uint level)
{
    float size = float(constants.input_face_size >> level);
    float2 texel = clamp(cube_uv.uv * size, 0.5, size - 0.5);
    float2 uv = float2(float(cube_uv.face) * size + texel.x, texel.y) / float2(6.0 * size, size);
    return constants.input_texture.SampleLevel(constants.input_sampler, uv, float(level));
}

/// Sample an environment map with a specific LOD
float4 sample_environment(FilteringConstants constants, float3 dir, float level)
{
    CubeUV cube_uv = dir_to_cube_uv(dir);
    float clamped = min(level, float(constants.input_levels - 1u));
    uint level0 = uint(clamped);
    uint level1 = min(level0 + 1u, constants.input_levels - 1u);
    return lerp(
        sample_face(constants, cube_uv, level0), sample_face(constants, cube_uv, level1), clamped - float(level0));
}

/// Hammersley sequence for quasi-random points
float2 hammersley_2d(uint i, uint n)
{
    float inv_n = 1.0 / float(n);
    float vdc = float(reversebits(i)) * 2.3283064365386963e-10; // 1/2^32
    return float2(float(i) * inv_n, vdc);
}

/// https://www.realtimerendering.com/raytracinggems/unofficial_RayTracingGems_v1.9.pdf#0004286901.INDD%3ASec28%3A303
float3 sample_cosine_hemisphere(float3 normal, inout uint rng)
{
    float cos_theta = 1.0 - 2.0 * GetRandomFloat(rng);
    float phi = TwoPi * GetRandomFloat(rng);
    float sin_theta = sqrt(max(1.0 - cos_theta * cos_theta, 0.0));
    float3 direction = normal + float3(sin_theta * cos(phi), sin_theta * sin(phi), cos_theta);
    float len_sq = dot(direction, direction);
    if (len_sq < 1e-8)
        return normal;
    return direction * rsqrt(len_sq);
}

float ggx_vndf_pdf(float3 i, float NdotH, float roughness)
{
    float ndf = D_GGX(roughness, NdotH);

    // Common terms
    float2 ai = roughness * i.xy;
    float len2 = dot(ai, ai);
    float t = sqrt(len2 + i.z * i.z);
    if (i.z >= 0.0)
    {
        float a = roughness;
        float s = 1.0 + length(i.xy);
        float a2 = a * a;
        float s2 = s * s;
        float k = (1.0 - a2) * s2 / (s2 + a2 * i.z * i.z);
        return ndf / (2.0 * (k * i.z + t));
    }

    // Backfacing case
    return ndf * (t - i.z) / (2.0 * len2);
}

/// pseudo-random numbers using RNG
float4 sample_noise(uint2 pixel_coords)
{
    uint rng_state = (pixel_coords.x * 3966231743u) ^ (pixel_coords.y * 3928936651u);
    float2 rnd = GetRandomFloat2(rng_state);
    return float4(rnd, 0.0, 0.0);
}

/// Calculate LOD for environment map lookup using filtered importance sampling
float calculate_environment_map_lod(float pdf, float width, float samples)
{
    // Solid angle of current sample
    float omega_s = 1.0 / (samples * pdf);

    // Solid angle of a texel in the environment map
    float omega_p = 4.0 * Pi / (6.0 * width * width);

    // Filtered importance sampling: compute the correct LOD
    return 0.5 * log2(omega_s / omega_p);
}

// Writes texel `coords` of the bordered face `face` of the output.
void store_output(FilteringConstants constants, uint2 coords, uint face, float3 value)
{
    StorageRef output_texture = { constants.output_texture, 0u };
    output_texture.Store(uint2(face * (constants.output_face_size + 2u) + coords.x, coords.y), float4(value, 1.0));
}

// One sample of Bevy's generate_radiance_map: sample `i` of `sample_count` around `normal`, weighted by N.L and the
// geometric term, added to `radiance` and `total_weight`.
void add_radiance_sample(
    FilteringConstants constants, float3 normal, float roughness, float2 noise, uint i, inout float3 radiance,
    inout float total_weight)
{
    uint sample_count = constants.sample_count;
    float source_width = float(constants.input_face_size);
    // For a perfect reflection, the view direction is the normal.
    float3 view = normal;

    // Get sample coordinates from Hammersley sequence with blue noise offset
    float2 xi = hammersley_2d(i, sample_count);
    xi = frac(xi + noise); // Apply Cranley-Patterson rotation

    // Sample the GGX distribution with the spherical-cap VNDF method
    float3 light_dir = sample_visible_ggx(xi, roughness, normal, view);

    // Calculate weight (N·L)
    float NdotL = dot(normal, light_dir);

    if (NdotL > 0.0)
    {
        // Reconstruct the microfacet half-vector from view and light and compute PDF terms
        float3 half_vector = normalize(view + light_dir);
        float NdotH = dot(normal, half_vector);
        float NdotV = dot(normal, view);

        // Get the geometric shadowing term
        float G = G_Smith(NdotV, NdotL, roughness);

        // PDF that matches the bounded-VNDF sampling
        float pdf = ggx_vndf_pdf(view, NdotH, roughness);

        // Calculate LOD using filtered importance sampling
        // This is crucial to avoid fireflies and improve quality
        float lod = calculate_environment_map_lod(pdf, source_width, float(sample_count));

        // Get source mip level - ensure we don't go negative
        float source_mip = max(0.0, lod);

        // Sample environment map with the light direction
        float3 sample_color = sample_environment(constants, light_dir, source_mip).rgb;

        // Accumulate weighted sample, including geometric term
        radiance += sample_color * NdotL * G;
        total_weight += NdotL * G;
    }
}

// The filtered radiance from the sums of the samples: their radiance over their weight.
float3 get_mean_radiance(float3 radiance, float total_weight)
{
    // Normalize by total weight
    return total_weight > 0.0 ? radiance / total_weight : float3(0.0);
}

// Bevy's generate_radiance_map.
[shader("compute")]
[numthreads(8, 8, 1)]
void GenerateRadianceMap(uint3 global_id : SV_DispatchThreadID)
{
    FilteringConstants constants = LoadFilteringConstants();
    uint size = constants.output_face_size + 2u;

    uint2 coords = global_id.xy;
    uint face = global_id.z + GetPassHeader().z;

    if (any(coords >= size))
        return;

    // Convert texture coordinates to direction vector
    float3 normal = get_bordered_cube_dir(coords, face, constants.output_face_size);

    // Convert perceptual roughness to physical microfacet roughness
    float perceptual_roughness = constants.roughness;
    float roughness = perceptualRoughnessToRoughness(perceptual_roughness);

    // Skip sampling for mirror reflection (roughness = 0)
    if (roughness < 0.01)
    {
        store_output(constants, coords, face, sample_environment(constants, normal, 0.0).rgb);
        return;
    }

    // Get blue noise offset for stratification
    float2 noise = sample_noise(coords).rg;

    float3 radiance = float3(0.0);
    float total_weight = 0.0;
    for (uint i = 0u; i < constants.sample_count; i++)
        add_radiance_sample(constants, normal, roughness, noise, i, radiance, total_weight);

    // Write result to output texture
    store_output(constants, coords, face, get_mean_radiance(radiance, total_weight));
}

// The threads of a group of GenerateRadianceMapSplit.
static const uint SPLIT_THREADS = 64u;

// Each thread's sums of GenerateRadianceMapSplit: the radiance in xyz and the weight in w.
groupshared float4 s_radiance_sums[SPLIT_THREADS];

// Bevy's generate_radiance_map for a level with few texels, as the same samples: a group for each texel, whose threads
// take every SPLIT_THREADS-th sample each, and add their sums. With a thread for each texel, the few threads of a small
// level took up to 512 samples one after the other, and the filter's pass took up to 0.2 ms.
[shader("compute")]
[numthreads(64, 1, 1)]
void GenerateRadianceMapSplit(uint3 group_id : SV_GroupID, uint index : SV_GroupIndex)
{
    FilteringConstants constants = LoadFilteringConstants();
    uint2 coords = group_id.xy;
    uint face = group_id.z + GetPassHeader().z;

    float3 normal = get_bordered_cube_dir(coords, face, constants.output_face_size);
    float roughness = perceptualRoughnessToRoughness(constants.roughness);
    float2 noise = sample_noise(coords).rg;

    float3 radiance = float3(0.0);
    float total_weight = 0.0;
    for (uint i = index; i < constants.sample_count; i += SPLIT_THREADS)
        add_radiance_sample(constants, normal, roughness, noise, i, radiance, total_weight);

    s_radiance_sums[index] = float4(radiance, total_weight);
    GroupMemoryBarrierWithGroupSync();
    for (uint stride = SPLIT_THREADS / 2u; stride > 0u; stride /= 2u)
    {
        if (index < stride)
            s_radiance_sums[index] += s_radiance_sums[index + stride];
        GroupMemoryBarrierWithGroupSync();
    }

    if (index == 0u)
        store_output(constants, coords, face, get_mean_radiance(s_radiance_sums[0].xyz, s_radiance_sums[0].w));
}

// Sample `i` of Bevy's generate_irradiance_map around `normal`, for texel `coords` of `face`.
float3 get_irradiance_sample(FilteringConstants constants, float3 normal, uint2 coords, uint face, uint i)
{
    // Build a deterministic RNG seed for this pixel / sample
    // 4 randomly chosen 32-bit primes
    uint rng = (coords.x * 2131358057u) ^ (coords.y * 3416869721u) ^ (face * 1199786941u) ^ (i * 566200673u);

    // Sample a direction from the upper hemisphere around the normal
    float3 sample_dir = sample_cosine_hemisphere(normal, rng);

    // Sample environment with level 0 (no mip)
    return sample_environment(constants, sample_dir, 0.0).rgb;
}

// Bevy's generate_irradiance_map, with a group for each texel as GenerateRadianceMapSplit: a thread for each texel
// took 1024 samples one after the other.
[shader("compute")]
[numthreads(64, 1, 1)]
void GenerateIrradianceMap(uint3 group_id : SV_GroupID, uint index : SV_GroupIndex)
{
    FilteringConstants constants = LoadFilteringConstants();
    uint2 coords = group_id.xy;
    uint face = group_id.z + GetPassHeader().z;

    // Convert texture coordinates to direction vector
    float3 normal = get_bordered_cube_dir(coords, face, constants.output_face_size);

    // Use uniform sampling on a hemisphere
    float3 irradiance = float3(0.0);
    for (uint i = index; i < constants.sample_count; i += SPLIT_THREADS)
        irradiance += get_irradiance_sample(constants, normal, coords, face, i);

    s_radiance_sums[index] = float4(irradiance, 0.0);
    GroupMemoryBarrierWithGroupSync();
    for (uint stride = SPLIT_THREADS / 2u; stride > 0u; stride /= 2u)
    {
        if (index < stride)
            s_radiance_sums[index] += s_radiance_sums[index + stride];
        GroupMemoryBarrierWithGroupSync();
    }

    // Normalize by number of samples (cosine-weighted sampling already accounts for PDF)
    if (index == 0u)
        store_output(constants, coords, face, s_radiance_sums[0].xyz / float(constants.sample_count));
}
