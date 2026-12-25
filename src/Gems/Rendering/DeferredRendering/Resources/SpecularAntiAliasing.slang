// Geometric specular anti-aliasing: where the normal turns fast across a pixel, the roughness grows, so that a thin
// or curved surface keeps no highlight that is thinner than a pixel. A port of computeKernelRoughness and
// normalFiltering of Google's Filament v1.82.0, shaders/src/surface_lighting.fs, Apache License 2.0
// (https://github.com/google/filament/blob/v1.82.0/shaders/src/surface_lighting.fs,
// THIRD-PARTY-NOTICES.md), which cites:
// - Kaplanyan 2016, "Stable specular highlights".
// - Tokuyoshi 2017, "Error Reduction and Simplification for Shading Anti-Aliasing".
// - Tokuyoshi and Kaplanyan 2019, "Improved Geometric Specular Antialiasing".
//
// Changes from the source: the variance and the threshold are Filament's defaults (MaterialBuilder.h), not material
// parameters. Filament's frameUniforms.derivativesScale is a parameter, the view's render scale
// (GpuView.render_scale): FRenderer::prepareUpscaler in filament/src/details/Renderer.cpp (v1.82.0) sets
// it to 1 / the upscaling of the TAA. Magic also applies it to a render scale with no TAA, as the comment of the source
// at its use says ("DSR and TAAx4").
module "DeferredRendering/SpecularAntiAliasing";

// Filament's default _specularAntiAliasingVariance: the screen-space variance of the filter kernel.
static const float SPECULAR_ANTI_ALIASING_VARIANCE = 0.15;

// Filament's default _specularAntiAliasingThreshold: the most that the kernel adds to the squared roughness.
static const float SPECULAR_ANTI_ALIASING_THRESHOLD = 0.2;

// Filament's computeKernelRoughness, from the geometric normal in the world.
public float compute_kernel_roughness(float3 world_normal, float2 derivatives_scale)
{
    float3 du = ddx(world_normal);
    float3 dv = ddy(world_normal);

    // The specular AA factor that corrects for the resolution scaling: the derivatives of a pixel that the view draws
    // at a smaller size, scaled to a pixel of the output.
    float variance = SPECULAR_ANTI_ALIASING_VARIANCE
                     * dot(float2(dot(du, du), dot(dv, dv)), derivatives_scale * derivatives_scale);
    return min(2.0 * variance, SPECULAR_ANTI_ALIASING_THRESHOLD);
}

// Filament's normalFiltering.
public float normal_filtering(float kernel_roughness, float perceptual_roughness)
{
    // This implementation is meant for deferred rendering in the original paper but we use it in forward rendering
    // as well (as discussed in Tokuyoshi and Kaplanyan 2019). The main reason is that the forward version requires an
    // expensive transform of the half vector by the tangent frame for every light. This is therefore an
    // approximation but it works well enough for our needs and provides an improvement over our original
    // implementation based on Vlachos 2015, "Advanced VR Rendering".
    float roughness = perceptual_roughness * perceptual_roughness;
    float square_roughness = saturate(roughness * roughness + kernel_roughness);

    return sqrt(sqrt(square_roughness));
}
