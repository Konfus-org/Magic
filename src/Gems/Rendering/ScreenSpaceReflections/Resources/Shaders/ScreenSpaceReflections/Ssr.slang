// The screen-space reflections: a port of Bevy's crates/bevy_pbr/src/ssr.wesl, with rand_f and rand_vec2f of
// crates/bevy_pbr/src/render/utils.wesl (in Core/Noise.slang), sample_visible_ggx of
// crates/bevy_pbr/src/render/pbr_lighting.wesl (in DeferredRendering/PbrLighting.slang), orthonormalize of
// crates/bevy_render/src/maths.wesl (GetOrthonormalBasis in Core/Math.slang), and pbr_input_from_deferred_gbuffer of
// crates/bevy_pbr/src/deferred/functions.wesl for what it reads of the G-buffer. Bevy v0.20.1, MIT or Apache-2.0,
// used under MIT (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The work is two compute passes with a thread for each pixel, in place of a full-screen fragment pass. Before the
//   light pass, MarchReflectionRays marches each ray through the depth and keeps where it hits. After it,
//   AddReflections reads a copy of the lit picture at each hit, as Bevy's post_process_write does, and writes the
//   picture.
// - Magic's heap has images of floats only, so the G-buffer is the prepass's two RGBA8 targets, the unpacked words of
//   Bevy's deferred gbuffer: the base colour in sRGB and the perceptual roughness, then the reflectance, the metallic
//   and the occlusion. The normal is the prepass's normal. There are no clearcoat, no unlit and no lightmap.
// - There is no STBN texture, so the noise is the source's PCG fallback.
// - Where a ray misses, Bevy adds the environment map's specular light, scaled by (1 - (1 - miss) * fade). Here the
//   light pass adds that light for every surface, and MarchReflectionRays multiplies that scale into the specular
//   channel of the EnvironmentVisibility image. So the light pass also takes the sky's occlusion and the ambient
//   occlusion's specular occlusion, as before, and every layer of the transparency gets the sky's reflection. The same
//   scale goes into the alpha, which the sky occlusion leaves at 1, for a light of the reflections that the sky
//   occlusion must not dim (DeferredRendering/ReflectionLight.cs).
// - A pixel outside the roughness that the reflections cover gets no hits and keeps the sky's specular light whole.
// - ScreenSpaceReflectionsSettings has only the members that the passes read. The exponent of the march is 1, the
//   default of DeferredRendering/Raymarch.slang and of Bevy's linear_march_exponent, and the secant method is always
//   on, as Bevy's default use_secant.
module "ScreenSpaceReflections/Ssr";
import Core.Noise;
import Core.Math;
import Core.Heap;
import Core.Pass;
import View.View;
import Surface.MaterialSurface;
import DeferredRendering.DepthNormal;
import DeferredRendering.PbrLighting;
import DeferredRendering.PbrFunctions;
import DeferredRendering.Raymarch;
import DeferredRendering.Layers;
import DeferredRendering.GBuffer;

// The twin of ScreenSpaceReflectionsSettings in ScreenSpaceReflectionsSettings.cs: Bevy's
// ScreenSpaceReflectionsUniform.
public struct ScreenSpaceReflectionsSettings
{
    public float min_perceptual_roughness;
    public float min_perceptual_roughness_fully_active;
    public float max_perceptual_roughness_starts_to_fade;
    public float max_perceptual_roughness;
    public float thickness;
    public uint linear_steps;
    public uint bisection_steps;
}

// The value of a pixel of the hits that a ray misses: no hit lies at the far corner, as a hit's UV is kept below it.
static const float2 MISS = float2(1.0, 1.0);
static const float MAX_HIT_UV = 65534.0 / 65535.0;

// The twin of SsrConstants in SsrConstants.cs: what the passes read.
public struct SsrConstants
{
    public ScreenSpaceReflectionsSettings ssr_settings;
    public ViewRef view;
    // The copy of the lit picture that AddReflections samples at the hits: the source's color_texture.
    public TextureRef color_texture;
    // The lit picture, which AddReflections writes.
    public uint color_target;
    public DepthInputs depth;
    public TextureRef normal;
    public TextureRef albedo;
    public TextureRef metallic;
    // The sampler that lets us sample from the color framebuffer.
    public SamplerRef color_sampler;
    // Where each pixel's ray hits, as a UV of the picture, or MISS: MarchReflectionRays writes it, and
    // AddReflections reads it.
    public uint hits;
    // The part of the sky's light that reaches each surface (SurfaceImages.cs of DeferredRendering), which
    // MarchReflectionRays writes.
    public ImageRef environment_visibility;
    // The constants of the transparency's layers (GBuffer.Layers in GBuffer.cs of DeferredRendering); 0 for none.
    public uint layers;
    // 1 while the ScreenSpaceReflections.Raw debug view shows: the pass writes the reflected light alone.
    public uint is_raw;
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

/// Returns whether the ray hits, and where, as a UV of the picture.
///
/// The general approach here is similar to [1]. We first project the reflection
/// ray into screen space. Then we perform uniform steps along that screen-space
/// reflected ray, converting each step to view space.
///
/// [1]: https://lettier.github.io/3d-game-shaders-for-beginners/screen-space-reflection.html
bool evaluate_ssr(SsrConstants constants, GpuView view, float3 R_world, float3 P_world, float jitter, out float2 hit_uv)
{
    float2 depth_size = float2(constants.depth.depth_prepass_texture.GetSize(0u));

    DepthRayMarch raymarch = depth_ray_march_new_from_depth(depth_size);
    depth_ray_march_from_cs(raymarch, view.position_world_to_ndc(P_world));
    depth_ray_march_to_ws_dir(raymarch, view, normalize(R_world));
    raymarch.linear_steps = constants.ssr_settings.linear_steps;
    raymarch.bisection_steps = constants.ssr_settings.bisection_steps;
    raymarch.use_secant = true;
    raymarch.depth_thickness_linear_z = constants.ssr_settings.thickness;
    raymarch.jitter = jitter;
    raymarch.march_behind_surfaces = false;

    DepthRayMarchResult raymarch_result = depth_ray_march_march(constants.depth, view, raymarch);
    hit_uv = raymarch_result.hit_uv;
    return raymarch_result.hit;
}

// What a pixel's ray is: drawn from its BRDF with the pixel's noise, the same in both passes.
struct SsrRay
{
    float3 world_position;
    float3 direction;
    float3 value_over_pdf;
    float fade;
    float jitter;
}

// The ray of the pixel, or false when the pixel has no surface or its roughness is outside the reflections'.
bool get_ray(SsrConstants constants, GpuView view, uint2 pixel, out SsrRay ray)
{
    ray.world_position = float3(0.0);
    ray.direction = float3(0.0, 1.0, 0.0);
    ray.value_over_pdf = float3(0.0);
    ray.fade = 0.0;
    ray.jitter = 0.0;

    float depth = constants.depth.depth_prepass_texture.Load(int2(pixel), 0).r;

    // The sky, with no surface, reflects nothing.
    if (depth <= 0.0)
        return false;

    // pbr_input_from_deferred_gbuffer.
    MaterialSurface surface = ReadGBuffer(constants.albedo, constants.metallic, constants.normal, int2(pixel));
    float perceptual_roughness = surface.material.perceptual_roughness;
    float3 world_position = get_world_position(view, int2(pixel), depth);
    float3 V = calculate_view(view, float4(world_position, 1.0), view.is_orthographic());
    ScreenSpaceReflectionsSettings ssr_settings = constants.ssr_settings;

    // Bevy's use_ssr: the reflections cover this roughness only.
    if (perceptual_roughness > ssr_settings.max_perceptual_roughness || perceptual_roughness < ssr_settings.min_perceptual_roughness)
        return false;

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

    // Build a basis for sampling the BRDF.
    float3x3 tangent_to_world = GetOrthonormalBasis(surface.N);

    float roughness = perceptualRoughnessToRoughness(perceptual_roughness);
    float3 F0 = calculate_F0(surface.material.base_color.rgb, surface.material.metallic, surface.material.reflectance);

    // Fallback to PCG-based procedural noise.
    // We use a XOR-sum of products with large primes to decorrelate the
    // seed from the screen-space coordinates and frame count, avoiding
    // visible "crawling" artifacts.
    uint state = (pixel.x * 2131358057u) ^ (pixel.y * 3416869721u) ^ (view.frame_count * 1199786941u);
    float2 urand = GetRandomFloat2(state);
    ray.jitter = GetRandomFloat(state);

    // Sample the BRDF.
    float3 N_tangent = float3(0.0, 0.0, 1.0);
    float3 V_tangent = mul(tangent_to_world, V);

    BrdfSample brdf_sample = sample_specular_brdf(V_tangent, roughness, F0, urand, N_tangent);
    ray.world_position = world_position;
    ray.direction = mul(brdf_sample.wi, tangent_to_world);
    ray.value_over_pdf = brdf_sample.value_over_pdf;
    ray.fade = fade;
    return true;
}

// The first pass, before the light pass: marches each pixel's ray through the depth, keeps where it hits, and scales
// the specular channel and the alpha of the sky's visibility by the part of the sky that the reflection still sees,
// Bevy's (1 - (1 - miss) * fade). It writes 1 into the layers of the transparency, which the rays do not cover.
[shader("compute")]
[numthreads(8, 8, 1)]
public void MarchReflectionRays(uint3 id : SV_DispatchThreadID)
{
    SsrConstants constants = LoadConstants<SsrConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    uint2 size = constants.depth.depth_prepass_texture.GetSize(0u);
    if (any(id.xy >= size))
        return;

    StorageRef hits = { constants.hits, 0u };
    float2 hit = MISS;
    float sky = 1.0;
    SsrRay ray;
    float2 hit_uv;
    if (get_ray(constants, view, id.xy, ray) && evaluate_ssr(constants, view, ray.direction, ray.world_position, ray.jitter, hit_uv))
    {
        hit = min(saturate(hit_uv), float2(MAX_HIT_UV));
        sky = 1.0 - ray.fade;
    }

    hits.Store(id.xy, float4(hit, 0.0, 1.0));
    constants.environment_visibility.Store(id.xy, 0u, float4(1.0, sky, 1.0, sky));

    for (uint layer = 0u; layer < LAYER_COUNT; layer++)
    {
        float depth;
        float3 N;
        uint mesh_flags;
        if (LoadLayerPoint(constants.layers, id.xy, layer, depth, N, mesh_flags))
            constants.environment_visibility.Store(id.xy, layer + 1u, float4(1.0));
    }
}

// The second pass, after the light pass: adds the lit picture at each hit, through the BRDF's sample, to the picture.
[shader("compute")]
[numthreads(8, 8, 1)]
public void AddReflections(uint3 id : SV_DispatchThreadID)
{
    SsrConstants constants = LoadConstants<SsrConstants>();
    GpuView view = LoadConstants<GpuView>(constants.view.id);
    uint2 size = constants.color_texture.GetSize(0u);
    if (any(id.xy >= size))
        return;

    float4 fragment = constants.color_texture.Load(int2(id.xy), 0);

    // The raw view starts each pixel from black, so a pixel that reflects nothing shows none.
    StorageRef color_target = { constants.color_target, 0u };
    if (constants.is_raw != 0u)
    {
        color_target.Store(id.xy, float4(0.0, 0.0, 0.0, fragment.a));
        fragment = float4(0.0, 0.0, 0.0, fragment.a);
    }

    TextureRef hits = { constants.hits };
    float2 hit_uv = hits.Load(int2(id.xy), 0).xy;
    SsrRay ray;
    if (all(hit_uv == MISS) || !get_ray(constants, view, id.xy, ray))
        return;

    float3 hit_light = constants.color_texture.SampleLevel(constants.color_sampler, hit_uv, 0.0).rgb;
    float3 indirect_light = (hit_light * ray.value_over_pdf) * ray.fade;
    color_target.Store(id.xy, float4(fragment.rgb + indirect_light, fragment.a));
}
