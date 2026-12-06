// The ambient occlusion that the forward shading reads, through the constants of the gem that makes it. Without that
// gem, nothing is occluded.
//
// The AmbientOcclusion gem fills this module. It is a port of the SCREEN_SPACE_AMBIENT_OCCLUSION branch of
// pbr_input_from_standard_material in crates/bevy_pbr/src/render/pbr_fragment.wesl, and of ssao_multibounce in
// crates/bevy_pbr/src/ssao/utils.wesl, Bevy v0.20.1, MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md of the
// AmbientOcclusion gem).
//
// Changes from the source:
// - The visibility comes from the gem's texture through the heap, in place of Bevy's
//   screen_space_ambient_occlusion_texture. The texture has half the view's size, as Filament's default
//   AmbientOcclusionOptions::resolution of 0.5, so LoadOcclusion brings it to the fragment's pixel with the depth
//   weights of Filament's evaluateSSAO (ForwardRendering/HalfSize.slang). The depth of a tap comes from XeGTAO's
//   view-space depths, and the bent normal is weighted with the visibility.
// - get_surface_occlusion returns the diffuse and the specular occlusion of the ambient occlusion alone. Forward.slang
//   combines them with the occlusion of the material's texture.
// - With no constants (id 0), it returns no occlusion, as Bevy does without SCREEN_SPACE_AMBIENT_OCCLUSION.
// - The texture holds XeGTAO's bent normal too, in view space, as its XE_GTAO_COMPUTE_BENT_NORMALS build writes it:
//   rgb the bent normal * 0.5 + 0.5 and a the visibility. Bevy has no bent normals. The specular occlusion is the
//   cones of XeGTAO's sample in place of Bevy's Lagarde: SpecularAO_Cones and sphericalCapsIntersection of
//   Source/Rendering/Shaders/Filament/ambient_occlusion.va.fs, with FastAcos and FastAcosPositive of
//   Source/Rendering/Shaders/vaShared.hlsl, XeGTAO commit a5b1686c, MIT, from Google's Filament, Apache-2.0
//   (THIRD-PARTY-NOTICES.md of the AmbientOcclusion gem). The bent normal goes to the world, where the shading reads
//   the sky's diffuse light along normalize(N + bent normal), as that sample's evaluateIBL does.
module "ForwardRendering/AmbientOcclusion";
import Core.Heap;
import Core.Pass;
import ForwardRendering.PbrLighting;
import ForwardRendering.HalfSize;
import ForwardRendering.View;

// The heap id of the constants of the ambient occlusion; 0 when no gem makes it.
public struct AmbientOcclusionRef
{
    public uint id;
}

// The twin of AmbientOcclusionConstants in the AmbientOcclusion gem's Renderer.cs.
public struct AmbientOcclusionConstants
{
    // Each second pixel of the view: rgb its bent normal in view space * 0.5 + 0.5, a its visibility, 1 where nothing
    // occludes it.
    public TextureRef occlusion;
    // The view-space depth of each pixel of occlusion: the first level of XeGTAO's working depths.
    public TextureRef depth;
    // The size of occlusion and depth in pixels: half the view's, rounded up.
    public uint2 size;
}

// The bent normal * 0.5 + 0.5 and the visibility at a pixel of the view, from the half-size texture.
float4 LoadOcclusion(AmbientOcclusionConstants constants, int2 pixel, float view_depth)
{
    HalfSizeTaps taps = GetHalfSizeTaps(pixel, int2(constants.size));
    float4 term = float4(0.0);
    float total = 0.0;
    for (uint i = 0u; i < 4u; i++)
    {
        float w = GetHalfSizeWeight(taps.bilinear[i], view_depth, constants.depth.Load(taps.pixels[i], 0).x);
        term += constants.occlusion.Load(taps.pixels[i], 0) * w;
        total += w;
    }

    return term / total;
}

// How much of the light that is not direct reaches a surface: for its diffuse light, per channel, and for its
// specular light.
public struct SurfaceOcclusion
{
    public float3 diffuse;
    public float specular;
    // The unit direction in the world along which the unoccluded light comes in: the normal where nothing occludes.
    public float3 bent_normal;
}

static const float VA_PI = 3.1415926535897932384626433832795;

float Sq(float x)
{
    return x * x;
}

float FastSqrt(float x)
{
    // http://h14s.p5r.org/2012/09/0x5f3759df.html, [Drobot2014a] Low Level Optimizations for GCN
    // https://blog.selfshadow.com/publications/s2016-shading-course/activision/s2016_pbs_activision_occlusion.pdf slide 63
    return asfloat(0x1fbd1df5 + (asint(x) >> 1));
}

float FastAcos(float inX)
{
    float x = abs(inX);
    float res = -0.156583f * x + VA_PI * 0.5;
    res *= FastSqrt(1.0f - x); // consider using normal sqrt here?
    return (inX >= 0) ? res : VA_PI - res;
}

// Approximates acos(x) with a max absolute error of 9.0x10^-3.
// Input [0, 1]
float FastAcosPositive(float x)
{
    float p = -0.1565827f * x + 1.570796f;
    return p * sqrt(1.0 - x);
}

float sphericalCapsIntersection(float cosCap1, float cosCap2, float cosDistance)
{
    // Oat and Sander 2007, "Ambient Aperture Lighting"
    // Approximation mentioned by Jimenez et al. 2016
    float r1 = FastAcosPositive(cosCap1);
    float r2 = FastAcosPositive(cosCap2);
    float d = FastAcos(cosDistance);

    // We work with cosine angles, replace the original paper's use of
    // cos(min(r1, r2)) with max(cosCap1, cosCap2)
    // We also remove a multiplication by 2 * PI to simplify the computation
    // since we divide by 2 * PI in computeBentSpecularAO()

    if (min(r1, r2) <= max(r1, r2) - d)
    {
        return 1.0 - max(cosCap1, cosCap2);
    }
    else if (r1 + r2 <= d)
    {
        return 0.0;
    }

    float delta = abs(r1 - r2);
    float x = 1.0 - saturate((d - delta) / max(r1 + r2 - delta, 1e-4));
    // simplified smoothstep()
    float area = Sq(x) * (-2.0 * x + 3.0);
    return area * (1.0 - max(cosCap1, cosCap2));
}

// Magic: the bent normal and the reflected direction are passed in, where the source reads them from its
// MaterialInteraction.
float SpecularAO_Cones(float3 bentNormal, float3 reflected, float visibility, float roughness)
{
    // Jimenez et al. 2016, "Practical Realtime Strategies for Accurate Indirect Occlusion"

    // aperture from ambient occlusion
    float cosAv = sqrt(1.0 - visibility);
    // aperture from roughness, log(10) / log(2) = 3.321928
    float cosAs = exp2(-3.321928 * Sq(roughness));
    // angle betwen bent normal and reflection direction
    float cosB = dot(bentNormal, reflected);

    // Remove the 2 * PI term from the denominator, it cancels out the same term from
    // sphericalCapsIntersection()
    float ao = sphericalCapsIntersection(cosAv, cosAs, cosB) / (1.0 - cosAs);
    // Smoothly kill specular AO when entering the perceptual roughness range [0.1..0.3]
    // Without this, specular AO can remove all reflections, which looks bad on metals
    return lerp(1.0, ao, smoothstep(0.01, 0.09, roughness));
}

/// Approximates single-bounce ambient occlusion to multi-bounce ambient occlusion
/// https://blog.selfshadow.com/publications/s2016-shading-course/activision/s2016_pbs_activision_occlusion.pdf#page=78
float3 ssao_multibounce(float visibility, float3 base_color)
{
    let a = 2.0404 * base_color - 0.3324;
    let b = -4.7951 * base_color + 0.6417;
    let c = 2.7552 * base_color + 0.6903;
    let x = float3(visibility);
    return max(x, ((x * a + b) * x + c) * x);
}

public SurfaceOcclusion get_surface_occlusion(AmbientOcclusionRef occlusion, GpuView view, float2 frag_coord, float3 world_position, float3 base_color, float3 N, float3 R, float perceptual_roughness)
{
    SurfaceOcclusion surface;
    surface.diffuse = float3(1.0);
    surface.specular = 1.0;
    surface.bent_normal = N;
    if (occlusion.id == 0)
        return surface;

    AmbientOcclusionConstants constants = LoadConstants<AmbientOcclusionConstants>(occlusion.id);
    float4 term = LoadOcclusion(constants, int2(frag_coord), view.position_world_to_view(world_position).z);
    let ssao = term.a;
    surface.bent_normal = normalize(view.direction_view_to_world(term.rgb * 2.0 - 1.0));
    surface.diffuse = ssao_multibounce(ssao, base_color);
    // computeSpecularAO with SPECULAR_AMBIENT_OCCLUSION == SPECULAR_AO_BENT_NORMALS.
    let roughness = perceptualRoughnessToRoughness(perceptual_roughness);
    surface.specular = SpecularAO_Cones(surface.bent_normal, R, ssao, roughness);
    return surface;
}
