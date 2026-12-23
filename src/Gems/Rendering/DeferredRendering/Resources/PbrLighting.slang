// The BRDF and the direct light of a standard surface: a port of Bevy's crates/bevy_pbr/src/render/pbr_lighting.wesl,
// Bevy v0.20.1, MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md), which follows the Filament design doc.
//
// Changes from the source:
// - Only the base layer: Magic's materials have no clearcoat, anisotropy or light textures, so those paths and the
//   atmosphere's transmittance of the sun are not ported. F_AB is the polynomial, as Bevy's without DFG_LUT.
// - The light rows and the table of the rect lights are passed in, as Magic reads them from the heap, where Bevy reads
//   its view bindings.
// - The table of the rect lights is a 3D texture of two slices, where Bevy's is a 2D array of two layers
//   (DeferredRendering/Lights.slang). rect_light reads a layer at the centre of its slice.
// - Bevy's matrices are column-major and multiply a column vector. The same constructor here gives the transpose,
//   which multiplies a row vector, so each product of ltc_integrate_quad has its operands in the other order.
// - ltc_integrate_quad takes a tangent of its own where the view vector is along the normal, and rect_light keeps the
//   root of its table coordinate at 0 or more. Bevy's give a NaN there.
module "DeferredRendering/PbrLighting";
import Magic.Core.Heap;
import Magic.Core.Math;
import DeferredRendering.Lights;


public static const uint LAYER_BASE = 0u;

// Input to a lighting function for a single layer (either the base layer or the clearcoat layer).
public struct LayerLightingInput
{
    // The normal vector.
    public float3 N;
    // The reflected vector.
    public float3 R;
    // The normal vector ⋅ the view vector.
    public float NdotV;
    // The perceptual roughness of the layer.
    public float perceptual_roughness;
    // The roughness of the layer.
    public float roughness;
}

// Input to a lighting function (`point_light`, `spot_light`, `directional_light`).
public struct LightingInput
{
    public LayerLightingInput layers[1];
    // The world-space position.
    public float3 P;
    // The vector to the view.
    public float3 V;
    // The diffuse color of the material.
    public float3 diffuse_color;
    // The 0-1 metallic factor of the material.
    public float metallic;
    // Specular reflectance at the normal incidence angle.
    public float3 F0_dielectric;
    public float3 F0_metallic;
    // Magic: the reflectance of the surface, lerp(F0_dielectric, F0_metallic, metallic). Each light reads it, so the
    // code that fills the input works it out one time.
    public float3 F0;
    // Constants for the BRDF approximation. See `EnvBRDFApprox` in
    // <https://www.unrealengine.com/en-US/blog/physically-based-shading-on-mobile>. What we call `F_ab` they call `AB`.
    public float2 F_ab;
}

// Values derived from the `LightingInput` for both diffuse and specular lights.
public struct DerivedLightingInput
{
    // The half-vector between L, the incident light vector, and V, the view vector.
    public float3 H;
    // The normal vector ⋅ the incident light vector.
    public float NdotL;
    // The normal vector ⋅ the half-vector.
    public float NdotH;
    // The incident light vector ⋅ the half-vector.
    public float LdotH;
}

// distanceAttenuation is simply the square falloff of light intensity combined with a smooth attenuation at the edge
// of the light radius. light radius is a non-physical construct for efficiency purposes, because otherwise every light
// affects every fragment in the scene
public float getDistanceAttenuation(float distanceSquare, float inverseRangeSquared)
{
    return getRangeFalloff(distanceSquare, inverseRangeSquared) * 1.0 / max(distanceSquare, 0.0001);
}

// Falloff without the distance attenuation, for lights that have it baked-in (eg LTC lights)
public float getRangeFalloff(float distanceSquare, float inverseRangeSquared)
{
    float factor = distanceSquare * inverseRangeSquared;
    float smoothFactor = saturate(1.0 - factor * factor);
    return smoothFactor * smoothFactor;
}

// Normal distribution function (specular D). Based on https://google.github.io/filament/Filament.md.html#citation-walter07
// D_GGX(h,α) = α^2 / { π ((n⋅h)^2 (α2−1) + 1)^2 }
public float D_GGX(float roughness, float NdotH)
{
    float oneMinusNdotHSquared = 1.0 - NdotH * NdotH;
    float a = NdotH * roughness;
    float k = roughness / (oneMinusNdotHSquared + a * a);
    float d = k * k * (1.0 / Pi);
    return d;
}

// Visibility function (Specular G). V(v,l,a) = G(v,l,α) / { 4 (n⋅v) (n⋅l) } such that f_r becomes
// f_r(v,l) = D(h,α) V(v,l,α) F(v,h,f0) where
// V(v,l,α) = 0.5 / { n⋅l sqrt((n⋅v)^2 (1−α2) + α2) + n⋅v sqrt((n⋅l)^2 (1−α2) + α2) }
public float V_SmithGGXCorrelated(float roughness, float NdotV, float NdotL)
{
    float a2 = roughness * roughness;
    float lambdaV = NdotL * sqrt((NdotV - a2 * NdotV) * NdotV + a2);
    float lambdaL = NdotV * sqrt((NdotL - a2 * NdotL) * NdotL + a2);
    float v = 0.5 / (lambdaV + lambdaL);
    return v;
}

// Smith geometric shadowing function
public float G_Smith(float NdotV, float NdotL, float roughness)
{
    float k = roughness / 2.0;
    float GGXL = NdotL / (NdotL * (1.0 - k) + k);
    float GGXV = NdotV / (NdotV * (1.0 - k) + k);
    return GGXL * GGXV;
}

// Fresnel function, see https://google.github.io/filament/Filament.md.html#citation-schlick94
// F_Schlick(v,h,f_0,f_90) = f_0 + (f_90 − f_0) (1 − v⋅h)^5
public float3 F_Schlick_vec(float3 f0, float f90, float VdotH)
{
    // not using mix to keep the vec3 and float versions identical
    return f0 + (f90 - f0) * pow(1.0 - VdotH, 5.0);
}

public float F_Schlick(float f0, float f90, float VdotH)
{
    // not using mix to keep the vec3 and float versions identical
    return f0 + (f90 - f0) * pow(1.0 - VdotH, 5.0);
}

public float3 fresnel(float3 f0, float LdotH)
{
    // f_90 suitable for ambient occlusion
    // see https://google.github.io/filament/Filament.md.html#lighting/occlusion
    float f90 = saturate(dot(f0, float3(50.0 * 0.33)));
    return F_Schlick_vec(f0, f90, LdotH);
}

// Given distribution, visibility, and Fresnel term, calculates the final specular light.
// Multiscattering approximation: <https://google.github.io/filament/Filament.md.html#listing_energycompensationimpl>
public float3 specular_multiscatter(float D, float V, float3 F, float3 F0, float2 F_ab, float specular_intensity)
{
    float3 Fr = (specular_intensity * D * V) * F;
    // F_ab.x + F_ab.y is dfg.y in Filament. See section 9.5 and listing 29 in the Filament spec
    Fr *= 1.0 + F0 * (1.0 / (F_ab.x + F_ab.y) - 1.0);
    return Fr;
}

// N, V, and L must all be normalized.
public DerivedLightingInput derive_lighting_input(float3 N, float3 V, float3 L)
{
    DerivedLightingInput input;
    float3 H = normalize(L + V);
    input.H = H;
    input.NdotL = saturate(dot(N, L));
    input.NdotH = saturate(dot(N, H));
    input.LdotH = saturate(dot(L, H));
    return input;
}

// Returns L in the `xyz` components and the modified roughness in the `w` component.
public float4 compute_specular_layer_values_for_point_light(
    LightingInput input,
    uint layer,
    float3 V,
    float3 light_to_frag,
    float light_radius,
    float distance)
{
    // Unpack.
    float3 R = input.layers[layer].R;
    float a = input.layers[layer].roughness;

    // Representative Point Area Lights.
    // see http://blog.selfshadow.com/publications/s2013-shading-course/karis/s2013_pbs_epic_notes_v2.pdf p14-16
    float LtFdotR = dot(light_to_frag, R);

    // HACK: the following line is an amendment to fix a discontinuity when a surface intersects the light sphere.
    // See https://github.com/bevyengine/bevy/issues/13318. Clamping this dot product to be positive ensures
    // `centerToRay` lies on ray and not behind it.
    LtFdotR = max(0.0001, LtFdotR);

    float3 centerToRay = LtFdotR * R - light_to_frag;
    float3 closestPoint = light_to_frag + centerToRay * saturate(light_radius * rsqrt(dot(centerToRay, centerToRay)));
    float LspecLengthInverse = rsqrt(dot(closestPoint, closestPoint));

    // Karis 2013, page 14. The constant 2 (or 3) is hand tuned to fit reference.
    float a_prime = saturate(a + light_radius / (2.0 * distance));

    float3 L = closestPoint * LspecLengthInverse;
    return float4(L, a_prime);
}

// Cook-Torrance approximation of the microfacet model integration using Fresnel law F to model f_m
// f_r(v,l) = { D(h,α) G(v,l,α) F(v,h,f0) } / { 4 (n⋅v) (n⋅l) }
public float3 specular(LightingInput input, DerivedLightingInput derived_input, float roughness, float specular_intensity)
{
    // Unpack.
    float NdotV = input.layers[LAYER_BASE].NdotV;
    float3 F0 = input.F0;
    float NdotL = derived_input.NdotL;
    float NdotH = derived_input.NdotH;
    float LdotH = derived_input.LdotH;

    // Calculate distribution.
    float D = D_GGX(roughness, NdotH);
    // Calculate visibility.
    float V = V_SmithGGXCorrelated(roughness, NdotV, NdotL);
    // Calculate the Fresnel term.
    float3 F = fresnel(F0, LdotH);

    // Calculate the specular light.
    float3 Fr = specular_multiscatter(D, V, F, F0, input.F_ab, specular_intensity);
    return Fr;
}

// Diffuse BRDF, the Disney approximation. See https://google.github.io/filament/Filament.md.html#citation-burley12
public float Fd_Burley(LightingInput input, DerivedLightingInput derived_input)
{
    // Unpack.
    float roughness = input.layers[LAYER_BASE].roughness;
    float NdotV = input.layers[LAYER_BASE].NdotV;
    float NdotL = derived_input.NdotL;
    float LdotH = derived_input.LdotH;

    float f90 = 0.5 + 2.0 * roughness * LdotH * LdotH;
    float lightScatter = F_Schlick(1.0, f90, NdotL);
    float viewScatter = F_Schlick(1.0, f90, NdotV);
    return lightScatter * viewScatter * (1.0 / Pi);
}

// Scale/bias approximation. Polynomial approximation, see
// https://www.unrealengine.com/en-US/blog/physically-based-shading-on-mobile
public float2 F_AB(float perceptual_roughness, float NdotV)
{
    float4 c0 = float4(-1.0, -0.0275, -0.572, 0.022);
    float4 c1 = float4(1.0, 0.0425, 1.04, -0.04);
    float4 r = perceptual_roughness * c0 + c1;
    float a004 = min(r.x * r.x, exp2(-9.28 * NdotV)) * r.x + r.y;
    // Keep F_ab positive to avoid divide-by-zero in downstream BRDF terms.
    float f_ab_epsilon = 0.00005;
    return max(float2(-1.04, 1.04) * a004 + r.zw, float2(f_ab_epsilon));
}

public float3 EnvBRDFApprox(float3 F0, float2 F_ab)
{
    return F0 * F_ab.x + F_ab.y;
}

public float perceptualRoughnessToRoughness(float perceptualRoughness)
{
    // clamp perceptual roughness to prevent precision problems
    // According to Filament design 0.089 is recommended for mobile
    // Filament uses 0.045 for non-mobile
    float clampedPerceptualRoughness = clamp(perceptualRoughness, 0.089, 1.0);
    return clampedPerceptualRoughness * clampedPerceptualRoughness;
}

// Remaps the roughness of a point light's representative point, as Bevy's specular_fix_remap.
public float specular_fix_remap(float a)
{
    float inv_a_sq = (1.0 - a) * (1.0 - a);
    return 1.0 - inv_a_sq * inv_a_sq;
}

public float3 point_light(GpuLight light, LightingInput input, bool enable_diffuse)
{
    // Unpack.
    float3 diffuse_color = input.diffuse_color;
    float3 P = input.P;
    float3 N = input.layers[LAYER_BASE].N;
    float3 V = input.V;

    float3 light_to_frag = light.position_radius.xyz - P;
    float3 L = normalize(light_to_frag);
    float distance_square = dot(light_to_frag, light_to_frag);
    float distance = sqrt(distance_square);
    float rangeAttenuation = getDistanceAttenuation(distance_square, light.color_inverse_square_range.w);

    // Magic: a point out of the range of the light takes none of its light: the result is a product with the range
    // attenuation, which is 0 there. A cluster holds each light that reaches a part of it, so many of its points are
    // out of the range.
    if (rangeAttenuation == 0.0)
        return float3(0.0);

    // Base layer
    float a = input.layers[LAYER_BASE].roughness;
    float4 specular_L_a_prime = compute_specular_layer_values_for_point_light(
        input, LAYER_BASE, V, light_to_frag, light.position_radius.w, distance);
    float3 L_spec = specular_L_a_prime.xyz;
    float a_prime = specular_L_a_prime.w;
    DerivedLightingInput specular_derived_input = derive_lighting_input(N, V, L_spec);

    float normalizationFactor = a / a_prime;
    float specular_intensity = normalizationFactor * normalizationFactor;

    float brdf_roughness = lerp(a, a_prime, specular_fix_remap(a));

    float3 specular_light = specular(input, specular_derived_input, brdf_roughness, specular_intensity);

    // Horizon clipping: the area light's visible solid angle shrinks as it goes below the surface.
    float light_radius = light.position_radius.w;
    if (light_radius > 0.0)
    {
        float solid_angle = light_radius * light_radius / (distance * distance);
        specular_light *= saturate(specular_derived_input.NdotL / max(specular_derived_input.NdotL + solid_angle, 1e-4));
    }

    // Diffuse.
    // Comes after specular since its N⋅L is used in the lighting equation.
    DerivedLightingInput derived_input = derive_lighting_input(N, V, L);
    float3 diffuse = float3(0.0);
    if (enable_diffuse)
        diffuse = diffuse_color * Fd_Burley(input, derived_input);

    // See https://google.github.io/filament/Filament.md.html#mjx-eqn-pointLightLuminanceEquation
    // Lout = f(v,l) Φ / { 4 π d^2 }⟨n⋅l⟩
    // where
    // f(v,l) = (f_d(v,l) + f_r(v,l)) * light_color
    // Φ is luminous power in lumens
    // our rangeAttenuation = 1 / d^2 multiplied with an attenuation factor for smoothing at the edge of the non-physical maximum light radius
    float3 color_times_NdotL = diffuse * derived_input.NdotL + specular_light * specular_derived_input.NdotL;

    return color_times_NdotL * light.color_inverse_square_range.rgb * rangeAttenuation;
}

public float3 spot_light(GpuLight light, LightingInput input, bool enable_diffuse)
{
    // calculate attenuation based on filament formula https://google.github.io/filament/Filament.html#listing_glslpunctuallight
    float3 light_to_frag = light.position_radius.xyz - input.P.xyz;
    float attenuation = light.get_spot_cone(light_to_frag);
    float spot_attenuation = attenuation * attenuation;

    // Magic: the attenuation comes before the point light, so that a point out of the cone pays for no point light.
    if (attenuation == 0.0)
        return float3(0.0);

    // reuse the point light calculations
    float3 point_light_color = point_light(light, input, enable_diffuse);

    return point_light_color * spot_attenuation;
}

public float3 directional_light(GpuDirectionalLight light, LightingInput input, bool enable_diffuse)
{
    // Unpack.
    float3 diffuse_color = input.diffuse_color;
    float3 N = input.layers[LAYER_BASE].N;
    float3 V = input.V;
    float roughness = input.layers[LAYER_BASE].roughness;

    float3 L = light.direction_to_light.xyz;
    DerivedLightingInput derived_input = derive_lighting_input(N, V, L);

    float3 diffuse = float3(0.0);
    if (enable_diffuse)
        diffuse = diffuse_color * Fd_Burley(input, derived_input);

    float3 specular_light = specular(input, derived_input, roughness, 1.0);

    float3 color = (diffuse + specular_light) * derived_input.NdotL;
    return color * light.color.rgb;
}

// Linearly Transformed Cosines (LTC) area light evaluation.
// Based on: Heitz et al. 2016, "Real-Time Polygonal-Light Shading with Linearly Transformed Cosines"
//
// Integrate one edge of the spherical polygon formed by the LTC-transformed quad.
// Implements Eq. 11 using a polynomial approximation based on https://advances.realtimerendering.com/s2016/s2016_ltc_rnd.pdf
// Using the equation as-is produces visible artifacts.
public float ltc_integrate_edge(float3 v1, float3 v2)
{
    float x = dot(v1, v2);
    float y = abs(x);
    float a = 0.8543985 + (0.4965155 + 0.0145206 * y) * y;
    float b = 3.4175940 + (4.1616724 + y) * y;
    float v = a / b;
    float theta_sintheta = x > 0.0 ? v : 0.5 * rsqrt(max(1.0 - x * x, 1e-7)) - v;
    return cross(v1, v2).z * theta_sintheta;
}

public float ltc_integrate_quad(float3 N, float3 V, float3 P, float3x3 Minv, float3 points[4])
{
    // Magic: the lobe is the same for each tangent where V is along N, and V - N * dot(V, N) has no direction there.
    float3 T1 = NormalizeSafe(V - N * dot(V, N), GetOrthonormalBasis(N)[0]);
    float3 T2 = -cross(N, T1);

    float3x3 Minv_local = mul(transpose(float3x3(T1, T2, N)), Minv);

    // Transform quad vertices into LTC-distorted space
    float3 L[4];
    L[0] = mul(points[0] - P, Minv_local);
    L[1] = mul(points[1] - P, Minv_local);
    L[2] = mul(points[2] - P, Minv_local);
    L[3] = mul(points[3] - P, Minv_local);

    // Clip against z >= 0 hemisphere (at most 5 verts output for a quad)

    // TODO: clipping could be made cheaper with a spherical proxy, see https://advances.realtimerendering.com/s2016/s2016_ltc_rnd.pdf slides 87-102
    float3 clipped[5];
    int n_clipped = 0;

    for (int i = 0; i < 4; i++)
    {
        float3 a = L[i];
        float3 b = L[(i + 1) % 4];
        if (a.z >= 0.0)
        {
            clipped[n_clipped] = a;
            n_clipped++;
        }
        if ((a.z >= 0.0) != (b.z >= 0.0))
        {
            float t = a.z / (a.z - b.z);
            clipped[n_clipped] = lerp(a, b, t);
            n_clipped++;
        }
    }

    if (n_clipped == 0)
        return 0.0;

    for (int i = 0; i < n_clipped; i++)
        clipped[i] = normalize(clipped[i]);

    // Sum edge integrals over clipped polygon
    float sum = 0.0;
    for (int i = 0; i < n_clipped; i++)
        sum += ltc_integrate_edge(clipped[i], clipped[(i + 1) % n_clipped]);

    return sum;
}

// Decodes a rect light packed into a `GpuLight` (see `LightRows.ToRect` in LightRows.cs).
public RectLight unpack_clustered_rect_light(GpuLight light)
{
    float4 rotation = light.light_custom_data;
    RectLight rect;
    rect.color = float4(light.color_inverse_square_range.xyz, 1.0);
    rect.position = light.position_radius.xyz;
    // width
    rect.width = light.position_radius.w;
    rect.right = quat_rotate(rotation, float3(1.0, 0.0, 0.0));
    // height
    rect.height = light.color_inverse_square_range.w;
    rect.up = quat_rotate(rotation, float3(0.0, 1.0, 0.0));
    rect.range = light.range;
    return rect;
}

public float3 rect_light(
    RectLight light,
    LightingInput input,
    bool enable_diffuse,
    VolumeRef area_light_luts,
    SamplerRef area_light_luts_sampler)
{
    // Unpack
    float3 diffuse_color = input.diffuse_color;
    float3 P = input.P;
    float3 N = input.layers[LAYER_BASE].N;
    float3 V = input.V;
    float NdotV = input.layers[LAYER_BASE].NdotV;
    float perceptual_roughness = input.layers[LAYER_BASE].perceptual_roughness;

    float3 light_to_frag = light.position - P;
    float distance_square = dot(light_to_frag, light_to_frag);
    float inverse_range_squared = 1.0 / max(light.range * light.range, 0.0001);
    float range_falloff = getRangeFalloff(distance_square, inverse_range_squared);

    // Magic: a point out of the range of the light takes none of its light, as in point_light.
    if (range_falloff == 0.0)
        return float3(0.0);

    float3 light_normal = cross(light.up, light.right);
    float3 hw = light.right * light.width * 0.5;
    float3 hh = light.up * light.height * 0.5;
    float3 corners[4];
    corners[0] = light.position + hw - hh;
    corners[1] = light.position - hw - hh;
    corners[2] = light.position - hw + hh;
    corners[3] = light.position + hw + hh;

    // Backface test
    if (dot(light_normal, P - corners[0]) <= 0.0)
        return float3(0.0);

    const float LUT_SCALE = 63.0 / 64.0;
    const float LUT_BIAS = 0.5 / 64.0;
    // Magic: NdotV can be a little more than 1 from the rounding of its two unit vectors.
    float2 uv = float2(perceptual_roughness, sqrt(max(1.0 - NdotV, 0.0))) * LUT_SCALE + LUT_BIAS;
    // Magic: the layers 0 and 1 of Bevy's array are the two slices of a 3D texture, whose centres are at 0.25 and
    // 0.75.
    float4 t1 = area_light_luts.SampleLevel(area_light_luts_sampler, float3(uv, 0.25), 0.0);
    float4 t2 = area_light_luts.SampleLevel(area_light_luts_sampler, float3(uv, 0.75), 0.0);

    // Reconstruct the GGX inverse-LTC matrix
    float3x3 Minv = float3x3(
        float3(t1.x, 0.0, t1.y),
        float3(0.0, 1.0, 0.0),
        float3(t1.z, 0.0, t1.w));
    float spec = ltc_integrate_quad(N, V, P, Minv, corners);

    // Use Lambertian diffuse, Burley would require a second LUT
    float3x3 identity = float3x3(
        float3(1.0, 0.0, 0.0),
        float3(0.0, 1.0, 0.0),
        float3(0.0, 0.0, 1.0));
    float diff = enable_diffuse ? ltc_integrate_quad(N, V, P, identity, corners) : 0.0;

    // t2.x encodes the bsdf magnitude and t2.y the fresnel direction
    float3 F0 = input.F0;
    float3 spec_weight = F0 * t2.x + (1.0 - F0) * t2.y;

    return (spec_weight * spec + diffuse_color * diff) * light.color.rgb * range_falloff;
}

// Bevy's sample_visible_ggx of crates/bevy_pbr/src/render/pbr_lighting.wesl, which the filter of the environment
// uses.
// https://gpuopen.com/download/Bounded_VNDF_Sampling_for_Smith-GGX_Reflections.pdf (Listing 1)
public float3 sample_visible_ggx(float2 xi, float roughness, float3 normal, float3 view)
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
    float phi = 2.0 * Pi * xi.x - Pi;
    float x = sin_theta * cos(phi);
    float y = sin_theta * sin(phi);
    float3 c_std = float3(x, y, z);

    // Rotate the sample so that the normal aligns with +Z
    float3 c = mul(c_std, GetOrthonormalBasis(n));

    // Half-vector in the standard frame
    float3 wm_std = c + wi_std;
    float3 wm_std_z = n * dot(n, wm_std);
    float3 wm_std_xy = wm_std_z - wm_std;

    // Unwarp back to original roughness and compute microfacet normal
    float3 H = normalize(alpha * wm_std_xy + wm_std_z);

    // Reflect view to obtain the outgoing (light) direction
    return reflect(-view, H);
}
