// The specular and diffuse filters of the sky's light: a port of crates/bevy_pbr/src/light_probe/environment_filter.wesl,
// with the helpers that it imports: rand_u, rand_f, rand_vec2f, hammersley_2d and sample_cosine_hemisphere of
// crates/bevy_pbr/src/render/utils.wesl, ggx_vndf_pdf and sample_visible_ggx of crates/bevy_pbr/src/render/pbr_lighting.wesl,
// and copysign and orthonormalize of crates/bevy_render/src/maths.wesl. Bevy v0.20.1, MIT or Apache-2.0, used under
// MIT (THIRD-PARTY-NOTICES.md). The cube helpers, D_GGX, G_Smith and perceptualRoughnessToRoughness are the ports in
// ForwardRendering/EnvironmentMap.slang and ForwardRendering/PbrLighting.slang.
//
// Changes from the source:
// - Magic has no cube textures and no texture arrays. The input is the environment's six faces side by side in a 2D
//   texture with its mip chain, in the order and with the UVs of dir_to_cube_uv. sample_environment reads it as Bevy's
//   texture_2d_array with a linear sampler that clamps: in each of the two levels round the wanted level, it clamps
//   the UV to the centres of the face's edge texels and samples bilinearly, then it blends the two levels.
// - An output is six faces side by side, each with a border of one texel all round (EnvironmentMap.slang). Each texel,
//   the border's too, filters the light around its own direction, so the border holds the light just past the face's
//   edge and the forward shading samples across the edges with no seam.
// - Without the bluenoise_texture feature, Bevy's sample_noise draws its noise from rand_vec2f, as here. The blue noise
//   path is not ported, nor the noise_size_bits and the mip_level that the shader does not read.
// - The constants are rows of a buffer from the heap: the pass header holds the buffer in x and the row in y. A row
//   adds the heap ids of the input and the output and the sizes of their faces to Bevy's FilteringConstants.
module "SkyLight/EnvironmentFilter";
import Core.Heap;
import Core.Pass;
import ForwardRendering.PbrLighting;
import ForwardRendering.EnvironmentMap;

static const float PI_2 = 6.283185307179586;

// The twin of FilteringConstants in the SkyLight gem's Renderer.cs.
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

FilteringConstants get_constants()
{
    PassHeader header = GetPassHeader();
    ArrayRef<FilteringConstants> rows = { header.x };
    return rows[header.y];
}

// The face of the input at `level`, sampled bilinearly with the UV clamped to the centres of its edge texels.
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
    return lerp(sample_face(constants, cube_uv, level0), sample_face(constants, cube_uv, level1), clamped - float(level0));
}

/// Generates a random u32 in range [0, u32::MAX].
///
/// `state` is a mutable reference to a u32 used as the seed.
///
/// Values are generated via "white noise", with no correlation between values.
/// In shaders, you often want spatial and/or temporal correlation. Use a different RNG method for these use cases.
///
/// https://www.pcg-random.org
/// https://www.reedbeta.com/blog/hash-functions-for-gpu-rendering
uint rand_u(inout uint state)
{
    state = state * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

/// Generates a random f32 in range [0, 1.0].
float rand_f(inout uint state)
{
    state = state * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return float((word >> 22u) ^ word) * asfloat(0x2f800004u);
}

/// Generates a random vec2<f32> where each value is in range [0, 1.0].
float2 rand_vec2f(inout uint state)
{
    float x = rand_f(state);
    float y = rand_f(state);
    return float2(x, y);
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
    float cos_theta = 1.0 - 2.0 * rand_f(rng);
    float phi = PI_2 * rand_f(rng);
    float sin_theta = sqrt(max(1.0 - cos_theta * cos_theta, 0.0));
    float3 direction = normal + float3(sin_theta * cos(phi), sin_theta * sin(phi), cos_theta);
    float len_sq = dot(direction, direction);
    if (len_sq < 1e-8)
        return normal;
    return direction * rsqrt(len_sq);
}

float copysign(float a, float b)
{
    return asfloat((asuint(a) & 0x7FFFFFFFu) | (asuint(b) & 0x80000000u));
}

/// Constructs a right-handed orthonormal basis from a given unit Z vector. Its columns are the x, y and z bases; a
/// struct of three columns keeps WGSL's mat3x3 * vec3 plain.
struct Basis
{
    float3 x_basis;
    float3 y_basis;
    float3 z_basis;
}

Basis orthonormalize(float3 z_basis)
{
    float sign = copysign(1.0, z_basis.z);
    float a = -1.0 / (sign + z_basis.z);
    float b = z_basis.x * z_basis.y * a;
    Basis basis;
    basis.x_basis = float3(1.0 + sign * z_basis.x * z_basis.x * a, sign * b, -sign * z_basis.x);
    basis.y_basis = float3(b, sign + z_basis.y * z_basis.y * a, -z_basis.y);
    basis.z_basis = z_basis;
    return basis;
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

/// https://gpuopen.com/download/Bounded_VNDF_Sampling_for_Smith-GGX_Reflections.pdf (Listing 1)
float3 sample_visible_ggx(float2 xi, float roughness, float3 normal, float3 view)
{
    float3 n = normal;
    float alpha = roughness;

    // Decompose view into components parallel/perpendicular to the normal
    float wi_n = dot(view, n);
    float3 wi_z = -n * wi_n;
    float3 wi_xy = view + wi_z;

    // Warp view vector to the unit-roughness configuration
    float3 wi_std = -normalize(alpha * wi_xy + wi_z);

    // Compute wi_std.z once for reuse
    float wi_std_z = dot(wi_std, n);

    // Bounded VNDF sampling
    // Compute the bound parameter k (Eq. 5) and the scaled z–limit b (Eq. 6)
    float s = 1.0 + length(wi_xy);
    float a = clamp(alpha, 0.0, 1.0);
    float a2 = a * a;
    float s2 = s * s;
    float k = (1.0 - a2) * s2 / (s2 + a2 * wi_n * wi_n);
    float b = wi_n > 0.0 ? k * wi_std_z : wi_std_z;

    // Sample a spherical cap in (-b, 1]
    float z = 1.0 - xi.y * (1.0 + b);
    float sin_theta = sqrt(max(0.0, 1.0 - z * z));
    float phi = 2.0 * PI * xi.x - PI;
    float x = sin_theta * cos(phi);
    float y = sin_theta * sin(phi);
    float3 c_std = float3(x, y, z);

    // Rotate the sample so that the normal aligns with +Z
    Basis TBN = orthonormalize(n);
    float3 c = TBN.x_basis * c_std.x + TBN.y_basis * c_std.y + TBN.z_basis * c_std.z;

    // Half-vector in the standard frame
    float3 wm_std = c + wi_std;
    float3 wm_std_z = n * dot(n, wm_std);
    float3 wm_std_xy = wm_std_z - wm_std;

    // Unwarp back to original roughness and compute microfacet normal
    float3 H = normalize(alpha * wm_std_xy + wm_std_z);

    // Reflect view to obtain the outgoing (light) direction
    return reflect(-view, H);
}

/// pseudo-random numbers using RNG
float4 sample_noise(uint2 pixel_coords)
{
    uint rng_state = (pixel_coords.x * 3966231743u) ^ (pixel_coords.y * 3928936651u);
    float2 rnd = rand_vec2f(rng_state);
    return float4(rnd, 0.0, 0.0);
}

/// Calculate LOD for environment map lookup using filtered importance sampling
float calculate_environment_map_lod(float pdf, float width, float samples)
{
    // Solid angle of current sample
    float omega_s = 1.0 / (samples * pdf);

    // Solid angle of a texel in the environment map
    float omega_p = 4.0 * PI / (6.0 * width * width);

    // Filtered importance sampling: compute the correct LOD
    return 0.5 * log2(omega_s / omega_p);
}

// Writes texel `coords` of the bordered face `face` of the output.
void store_output(FilteringConstants constants, uint2 coords, uint face, float3 value)
{
    StorageRef output_texture = { constants.output_texture, 0u };
    output_texture.Store(uint2(face * (constants.output_face_size + 2u) + coords.x, coords.y), float4(value, 1.0));
}

[shader("compute")]
[numthreads(8, 8, 1)]
void generate_radiance_map(uint3 global_id : SV_DispatchThreadID)
{
    FilteringConstants constants = get_constants();
    uint size = constants.output_face_size + 2u;
    float source_width = float(constants.input_face_size);

    uint2 coords = global_id.xy;
    uint face = global_id.z;

    if (any(coords >= size))
        return;

    // Convert texture coordinates to direction vector
    float3 normal = get_bordered_cube_dir(coords, face, constants.output_face_size);

    // For radiance map, view direction = normal for perfect reflection
    float3 view = normal;

    // Convert perceptual roughness to physical microfacet roughness
    float perceptual_roughness = constants.roughness;
    float roughness = perceptualRoughnessToRoughness(perceptual_roughness);

    // Get blue noise offset for stratification
    float4 vector_noise = sample_noise(coords);

    float3 radiance = float3(0.0);
    float total_weight = 0.0;

    // Skip sampling for mirror reflection (roughness = 0)
    if (roughness < 0.01)
    {
        radiance = sample_environment(constants, normal, 0.0).rgb;
        store_output(constants, coords, face, radiance);
        return;
    }

    // For higher roughness values, use importance sampling
    uint sample_count = constants.sample_count;

    for (uint i = 0u; i < sample_count; i++)
    {
        // Get sample coordinates from Hammersley sequence with blue noise offset
        float2 xi = hammersley_2d(i, sample_count);
        xi = frac(xi + vector_noise.rg); // Apply Cranley-Patterson rotation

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

    // Normalize by total weight
    if (total_weight > 0.0)
        radiance = radiance / total_weight;

    // Write result to output texture
    store_output(constants, coords, face, radiance);
}

[shader("compute")]
[numthreads(8, 8, 1)]
void generate_irradiance_map(uint3 global_id : SV_DispatchThreadID)
{
    FilteringConstants constants = get_constants();
    uint size = constants.output_face_size + 2u;

    uint2 coords = global_id.xy;
    uint face = global_id.z;

    if (any(coords >= size))
        return;

    // Convert texture coordinates to direction vector
    float3 normal = get_bordered_cube_dir(coords, face, constants.output_face_size);

    float3 irradiance = float3(0.0);

    // Use uniform sampling on a hemisphere
    for (uint i = 0u; i < constants.sample_count; i++)
    {
        // Build a deterministic RNG seed for this pixel / sample
        // 4 randomly chosen 32-bit primes
        uint rng = (coords.x * 2131358057u) ^ (coords.y * 3416869721u) ^ (face * 1199786941u) ^ (i * 566200673u);

        // Sample a direction from the upper hemisphere around the normal
        float3 sample_dir = sample_cosine_hemisphere(normal, rng);

        // Sample environment with level 0 (no mip)
        float3 sample_color = sample_environment(constants, sample_dir, 0.0).rgb;

        // Accumulate the contribution
        irradiance += sample_color;
    }

    // Normalize by number of samples (cosine-weighted sampling already accounts for PDF)
    irradiance = irradiance / float(constants.sample_count);

    // Write result to output texture
    store_output(constants, coords, face, irradiance);
}
