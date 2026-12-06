// The screen-space reflections: a port of Bevy's crates/bevy_pbr/src/ssr.wesl, with rand_f and rand_vec2f of
// crates/bevy_pbr/src/render/utils.wesl, sample_visible_ggx of crates/bevy_pbr/src/render/pbr_lighting.wesl and
// orthonormalize of crates/bevy_render/src/maths.wesl, and with pbr_input_from_deferred_gbuffer of
// crates/bevy_pbr/src/deferred/functions.wesl for what it reads of the G-buffer. Bevy v0.20.1, MIT or Apache-2.0,
// used under MIT (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The pass is a compute pass with a thread for each pixel, in place of a full-screen fragment pass. It reads a copy
//   of the lit picture, as Bevy's post_process_write does, and writes the picture.
// - Magic's heap has images of floats only, so the G-buffer is the prepass's two RGBA8 targets, the unpacked words of
//   Bevy's deferred gbuffer: the base colour in sRGB and the perceptual roughness, then the reflectance, the metallic
//   and the occlusion. The normal is the prepass's normal. There are no clearcoat, no unlit and no lightmap.
// - There is no STBN texture, so the noise is the source's PCG fallback.
// - Where a ray misses, the environment map's specular light is added, as Bevy's ENVIRONMENT_MAP path does, and it is
//   also scaled by the sky's occlusion (ForwardRendering/SkyOcclusion.slang) and the bent-normal specular occlusion
//   of the ambient occlusion (ForwardRendering/AmbientOcclusion.slang), as the forward shading scales it, so that the
//   sky does not shine in a room. Bevy's specular_occlusion from the G-buffer is 1, as its pbr_input_new.
// - The environment map has no reflection probes, so no cluster is looked up for one.
// - A pixel outside the roughness that the reflections cover is left as the forward shading lit it.
module "ScreenSpaceReflections/Ssr";
import Core.Heap;
import Core.Pass;
import ForwardRendering.View;
import ForwardRendering.PbrLighting;
import ForwardRendering.PbrFunctions;
import ForwardRendering.EnvironmentMap;
import ForwardRendering.SkyOcclusion;
import ForwardRendering.SkyOcclusionEffect;
import ForwardRendering.AmbientOcclusion;
import ForwardRendering.ScreenSpaceReflections;
import ForwardRendering.Raymarch;

// The twin of SsrConstants in the ScreenSpaceReflections gem's Renderer.cs: what the pass reads.
public struct SsrConstants
{
    public ScreenSpaceReflectionsSettings ssr_settings;
    public ViewRef view;
    // The copy of the lit picture that the rays sample: the source's color_texture.
    public TextureRef color_texture;
    // The lit picture, which the pass writes.
    public uint color_target;
    public DepthInputs depth;
    public TextureRef normals;
    public TextureRef deferred_base;
    public TextureRef deferred_properties;
    // The sampler that lets us sample from the color framebuffer.
    public SamplerRef color_sampler;
    public EnvironmentMapRef environment;
    public SkyOcclusionRef sky_occlusion;
    public AmbientOcclusionRef ambient_occlusion;
    public uint frame_count;
    // 1 while the ScreenSpaceReflections.Raw debug view shows: the pass writes the reflected light alone.
    public uint is_raw;
    public uint pad1;
}

// utils.wesl's PCG: https://www.pcg-random.org, https://www.reedbeta.com/blog/hash-functions-for-gpu-rendering
float rand_f(inout uint state)
{
    state = state * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return float((word >> 22u) ^ word) * asfloat(0x2f800004u);
}

float2 rand_vec2f(inout uint state)
{
    float x = rand_f(state);
    float y = rand_f(state);
    return float2(x, y);
}

float copysign(float a, float b)
{
    return asfloat((asuint(a) & 0x7FFFFFFFu) | (asuint(b) & 0x80000000u));
}

/// Constructs a right-handed orthonormal basis from a given unit Z vector. Its columns are the x, y and z bases.
struct Basis
{
    float3 x_basis;
    float3 y_basis;
    float3 z_basis;

    // The basis times a vector: Bevy's mat3x3 * vec3.
    float3 mul(float3 v) { return x_basis * v.x + y_basis * v.y + z_basis * v.z; }

    // A vector times the basis: Bevy's vec3 * mat3x3.
    float3 transposed_mul(float3 v) { return float3(dot(v, x_basis), dot(v, y_basis), dot(v, z_basis)); }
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
    float3 c = TBN.mul(c_std);

    // Half-vector in the standard frame
    float3 wm_std = c + wi_std;
    float3 wm_std_z = n * dot(n, wm_std);
    float3 wm_std_xy = wm_std_z - wm_std;

    // Unwarp back to original roughness and compute microfacet normal
    float3 H = normalize(alpha * wm_std_xy + wm_std_z);

    // Reflect view to obtain the outgoing (light) direction
    return reflect(-view, H);
}

struct BrdfSample
{
    float3 wi;
    float3 value_over_pdf;
}

BrdfSample sample_specular_brdf(float3 wo, float roughness, float3 F0, float2 urand, float3 N)
{
    BrdfSample brdf_sample;

    // Use VNDF sampling for the half-vector.
    float3 wi = sample_visible_ggx(urand, roughness, N, wo);
    float3 H = normalize(wo + wi);
    float NdotL = max(dot(N, wi), 0.0001);
    float NdotV = max(dot(N, wo), 0.0001);
    float VdotH = max(dot(wo, H), 0.0001);

    float3 F = F_Schlick_vec(F0, 1.0, VdotH);

    // Height-correlated Smith G2 / G1(V)
    float a2 = roughness * roughness;
    float lambdaV = NdotL * sqrt((NdotV - a2 * NdotV) * NdotV + a2);
    float lambdaL = NdotV * sqrt((NdotL - a2 * NdotL) * NdotL + a2);

    brdf_sample.wi = wi;
    brdf_sample.value_over_pdf = F * (NdotV * NdotL + lambdaV) / (lambdaV + lambdaL);

    return brdf_sample;
}

/// Returns the reflected color in the RGB channel and the specular occlusion in
/// the alpha channel.
///
/// The general approach here is similar to [1]. We first project the reflection
/// ray into screen space. Then we perform uniform steps along that screen-space
/// reflected ray, converting each step to view space.
///
/// [1]: https://lettier.github.io/3d-game-shaders-for-beginners/screen-space-reflection.html
float4 evaluate_ssr(SsrConstants constants, GpuView view, float3 R_world, float3 P_world, float jitter)
{
    float2 depth_size = float2(constants.depth.depth_prepass_texture.GetSize(0u));

    DepthRayMarch raymarch = depth_ray_march_new_from_depth(depth_size);
    depth_ray_march_from_cs(raymarch, view.position_world_to_ndc(P_world));
    depth_ray_march_to_ws_dir(raymarch, view, normalize(R_world));
    raymarch.linear_steps = constants.ssr_settings.linear_steps;
    raymarch.bisection_steps = constants.ssr_settings.bisection_steps;
    raymarch.use_secant = constants.ssr_settings.use_secant != 0u;
    raymarch.depth_thickness_linear_z = constants.ssr_settings.thickness;
    raymarch.jitter = jitter;
    raymarch.march_behind_surfaces = false;

    DepthRayMarchResult raymarch_result = depth_ray_march_march(constants.depth, view, raymarch);
    if (raymarch_result.hit)
    {
        return float4(
            constants.color_texture.SampleLevel(constants.color_sampler, raymarch_result.hit_uv, 0.0).rgb,
            0.0
        );
    }

    return float4(0.0, 0.0, 0.0, 1.0);
}

[shader("compute")]
[numthreads(8, 8, 1)]
public void cs_ssr(uint3 id : SV_DispatchThreadID)
{
    SsrConstants constants = LoadConstants<SsrConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    uint2 size = constants.color_texture.GetSize(0u);
    if (any(id.xy >= size))
        return;

    // The fragment's position, at the pixel's centre.
    float4 position = float4(float2(id.xy) + 0.5, 0.0, 1.0);

    // Sample the depth.
    float4 frag_coord = position;
    frag_coord.z = constants.depth.depth_prepass_texture.Load(int2(id.xy), 0).r;

    // Load the G-buffer data.
    float4 fragment = constants.color_texture.Load(int2(id.xy), 0);

    // The raw view starts each pixel from black, so a pixel that reflects nothing shows none.
    if (constants.is_raw != 0u)
    {
        StorageRef raw_target = { constants.color_target, 0u };
        raw_target.Store(id.xy, float4(0.0, 0.0, 0.0, fragment.a));
        fragment = float4(0.0, 0.0, 0.0, fragment.a);
    }

    // The sky, with no surface, reflects nothing.
    if (frag_coord.z <= 0.0)
        return;

    // pbr_input_from_deferred_gbuffer.
    float4 base_rough = constants.deferred_base.Load(int2(id.xy), 0);
    float4 props = constants.deferred_properties.Load(int2(id.xy), 0);
    float perceptual_roughness = base_rough.a;
    float3 base_color = pow(base_rough.rgb, float3(2.2));
    float3 reflectance = float3(props.r);
    float metallic = props.g;
    float3 N = normalize(constants.normals.Load(int2(id.xy), 0).xyz * 2.0 - 1.0);
    float3 world_position = view.position_ndc_to_world(view.frag_coord_to_ndc(frag_coord));
    float3 V = calculate_view(view, float4(world_position, 1.0), view.is_orthographic());
    ScreenSpaceReflectionsSettings ssr_settings = constants.ssr_settings;

    // Magic: a surface outside the roughness that the reflections cover kept the environment map's specular light in
    // the forward shading (Bevy's use_ssr), so the pass leaves it, where Bevy's would add that light a second time.
    if (perceptual_roughness > ssr_settings.max_perceptual_roughness || perceptual_roughness < ssr_settings.min_perceptual_roughness)
        return;

    // Don't do anything if the surface is too rough or too smooth
    float min_fade;
    if (ssr_settings.min_perceptual_roughness >= ssr_settings.min_perceptual_roughness_fully_active)
    {
        min_fade = step(ssr_settings.min_perceptual_roughness, perceptual_roughness);
    }
    else
    {
        min_fade = smoothstep(
            ssr_settings.min_perceptual_roughness,
            ssr_settings.min_perceptual_roughness_fully_active,
            perceptual_roughness
        );
    }

    float max_fade;
    if (ssr_settings.max_perceptual_roughness_starts_to_fade >= ssr_settings.max_perceptual_roughness)
    {
        max_fade = step(perceptual_roughness, ssr_settings.max_perceptual_roughness);
    }
    else
    {
        max_fade = 1.0 - smoothstep(
            ssr_settings.max_perceptual_roughness_starts_to_fade,
            ssr_settings.max_perceptual_roughness,
            perceptual_roughness
        );
    }

    float fade = saturate(min_fade) * saturate(max_fade);

    float3 ndc_position = view.frag_coord_to_ndc(float4(position.xy, frag_coord.z, 1.0));
    float2 uv = ndc_to_uv(ndc_position.xy);
    float2 dist = min(uv, float2(1.0) - uv);
    float2 fade_xy;
    if (ssr_settings.edge_fadeout_no_longer_active >= ssr_settings.edge_fadeout_fully_active)
    {
        fade_xy = step(float2(ssr_settings.edge_fadeout_no_longer_active), dist);
    }
    else
    {
        fade_xy = smoothstep(
            float2(ssr_settings.edge_fadeout_no_longer_active),
            float2(ssr_settings.edge_fadeout_fully_active),
            dist
        );
    }
    fade *= fade_xy.x * fade_xy.y;

    // Unpack the PBR input. Magic: the specular occlusion of the bent normals and the sky's occlusion, as the
    // forward shading takes them.
    SurfaceOcclusion surface_occlusion = get_surface_occlusion(
        constants.ambient_occlusion, view, position.xy, world_position, base_color, N, reflect(-V, N), perceptual_roughness);
    // The gbuffer has no material flags, so a reflected pixel is taken as solid; foliage is too rough to reflect.
    // Where the volumes leave none of the sky's reflection, its occlusion has nothing to scale.
    float sky_occlusion = get_sky_volumes(view, world_position).specular;
    if (sky_occlusion > 0.0)
        sky_occlusion *= get_sky_occlusion(constants.sky_occlusion, world_position, N, false);
    float specular_occlusion = surface_occlusion.specular * sky_occlusion;

    // Build a basis for sampling the BRDF.
    Basis tangent_to_world = orthonormalize(N);

    float roughness = perceptualRoughnessToRoughness(perceptual_roughness);
    float3 F0 = calculate_F0(base_color, metallic, reflectance);

    // Fallback to PCG-based procedural noise.
    // We use a XOR-sum of products with large primes to decorrelate the
    // seed from the screen-space coordinates and frame count, avoiding
    // visible "crawling" artifacts.
    uint state = (uint(position.x) * 2131358057u) ^ (uint(position.y) * 3416869721u) ^ (constants.frame_count * 1199786941u);
    float2 urand = rand_vec2f(state);
    float raymarch_jitter = rand_f(state);

    // Sample the BRDF.
    float3 N_tangent = float3(0.0, 0.0, 1.0);
    float3 V_tangent = tangent_to_world.transposed_mul(V);

    BrdfSample brdf_sample = sample_specular_brdf(V_tangent, roughness, F0, urand, N_tangent);
    float3 R_stochastic = tangent_to_world.mul(brdf_sample.wi);
    float3 brdf_sample_value_over_pdf = brdf_sample.value_over_pdf;

    // Do the raymarching.
    float4 ssr_specular = evaluate_ssr(constants, view, R_stochastic, world_position, raymarch_jitter);
    float3 indirect_light = (ssr_specular.rgb * brdf_sample_value_over_pdf) * fade;

    // Sample the environment map if necessary.
    //
    // This will take the specular part of the environment map into account.
    {
        // Calculate various other values needed for environment mapping.
        float env_roughness = perceptualRoughnessToRoughness(perceptual_roughness);
        float3 diffuse_color = calculate_diffuse_color(base_color, metallic, 0.0, 0.0);
        float NdotV = max(dot(N, V), 0.0001);
        float2 F_ab = F_AB(perceptual_roughness, NdotV);
        float3 F0_dielectric = calculate_F0_dielectric(reflectance);

        // Don't add stochastic noise to hits that sample the prefiltered env map.
        // The prefiltered env map already accounts for roughness.
        float3 R = reflect(-V, N);

        // Pack all the values into a structure.
        LightingInput lighting_input;
        lighting_input.layers[LAYER_BASE].NdotV = NdotV;
        lighting_input.layers[LAYER_BASE].N = N;
        lighting_input.layers[LAYER_BASE].R = R;
        lighting_input.layers[LAYER_BASE].perceptual_roughness = perceptual_roughness;
        lighting_input.layers[LAYER_BASE].roughness = env_roughness;
        lighting_input.P = world_position.xyz;
        lighting_input.V = V;
        lighting_input.diffuse_color = diffuse_color;
        lighting_input.metallic = metallic;
        lighting_input.F0_dielectric = F0_dielectric;
        lighting_input.F0_metallic = base_color;
        lighting_input.F_ab = F_ab;

        // Sample the environment map.
        //
        // We pass `true` for `found_diffuse_indirect` here because we only want
        // the specular part; the diffuse part was already accumulated in the
        // main PBR pass.
        EnvironmentMapLight environment_light = environment_map_light(constants.environment, lighting_input, N, true);

        // Accumulate the environment map light.
        // Note that we multiply by (1.0 - ssr_specular.a * fade) to occlude the
        // environment map if SSR hits.
        indirect_light += (view.exposure * environment_light.specular * specular_occlusion) * (1.0 - (1.0 - ssr_specular.a) * fade);
    }

    // Write the results.
    StorageRef color_target = { constants.color_target, 0u };
    color_target.Store(id.xy, float4(fragment.rgb + indirect_light, fragment.a));
}
