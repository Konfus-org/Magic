// The ambient occlusion that the shading reads from the SurfaceOcclusion image (SurfaceImages.cs of DeferredRendering).
// Where no pass writes the image, nothing is occluded.
//
// A port of the SCREEN_SPACE_AMBIENT_OCCLUSION branch of pbr_input_from_standard_material in
// crates/bevy_pbr/src/render/pbr_fragment.wesl, and of ssao_multibounce in crates/bevy_pbr/src/ssao/utils.wesl, Bevy
// v0.20.1, MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The visibility and the bent normal come from the image: rgb the bent normal in the world, which is the normal of
//   the surface when the gem that writes it finds none, and a the visibility. Bevy has no bent normals.
// - get_surface_occlusion returns the diffuse occlusion of the ambient occlusion alone. The caller combines it with
//   the occlusion of the material's texture.
// - The ambient occlusion gives no specular occlusion, where Bevy estimates one after Lagarde and de Rousiers 2014.
//   That estimate takes the whole reflection of a smooth surface near another one, and no pass draws the reflection
//   of that near surface in its place. It is SpecularAmbientOcclusion::NONE of Google's Filament, the value that a
//   material starts with and Filament's default on mobile (libs/filamat/include/filamat/MaterialBuilder.h, branch
//   main, Apache-2.0, THIRD-PARTY-NOTICES.md).
// - Where no pass writes the image, its bent normal is 0 and it returns no occlusion, as Bevy does without
//   SCREEN_SPACE_AMBIENT_OCCLUSION.
// - The shading reads the sky's diffuse light along normalize(N + bent normal), as evaluateIBL of XeGTAO's sample
//   does (THIRD-PARTY-NOTICES.md).
module "DeferredRendering/Occlusion";
import Magic.Core.Heap;

// How much of the diffuse light that is not direct reaches a surface, per channel.
public struct SurfaceOcclusion
{
    public float3 diffuse;
    // The unit direction in the world along which the unoccluded light comes in: the normal where nothing occludes.
    public float3 bent_normal;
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

// Bevy's SCREEN_SPACE_AMBIENT_OCCLUSION branch of pbr_input_from_standard_material
// (crates/bevy_pbr/src/render/pbr_fragment.wesl, v0.20.1, MIT or Apache-2.0, used under MIT): the diffuse occlusion is
// ssao_multibounce. The specular light is not occluded, as with Filament's SpecularAmbientOcclusion::NONE
// (libs/filamat/include/filamat/MaterialBuilder.h, branch main, Apache-2.0).
public SurfaceOcclusion get_surface_occlusion(ImageRef occlusion, uint2 pixel, uint layer, float3 base_color, float3 N)
{
    SurfaceOcclusion surface;
    surface.diffuse = float3(1.0);
    surface.bent_normal = N;
    float4 term = occlusion.Load(pixel, layer);
    if (all(term.rgb == 0.0))
        return surface;

    let ssao = term.a;
    surface.bent_normal = normalize(term.rgb);
    surface.diffuse = ssao_multibounce(ssao, base_color);
    return surface;
}
