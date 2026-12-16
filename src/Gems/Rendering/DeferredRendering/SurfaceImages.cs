using System.Numerics;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;

namespace Magic.DeferredRendering;

/// <summary>
/// The images of each view that the shading reads and other gems write: each one has a layer for the opaque surfaces
/// and a layer for each of the transparency's layers.
/// </summary>
public static class SurfaceImages
{
    /// <summary>
    /// The layers of each image: 0 for the opaque surfaces, then the transparency's layers, the nearest first.
    /// </summary>
    public const int Layers = 1 + TransparentLayers;

    /// <summary>
    /// The transparency's layers at each pixel, which a renderer resolves: the nearest transmissive and transparent
    /// surfaces in front of the opaque depth (<c>LAYER_COUNT</c> of <c>DeferredRendering/Layers.slang</c>).
    /// </summary>
    public const int TransparentLayers = 2;

    /// <summary>
    /// The part of the environment's light (<see cref="EnvironmentLight"/>) that reaches the surface, from 0 to 1: of
    /// its diffuse light in red, of its specular light in green, and in blue of the light that a surface lets through
    /// from behind it. In alpha, the part of the specular light that the screen-space reflections leave, which the sky
    /// occlusion does not dim: the light of the reflections (<see cref="ReflectionLight"/>) reads it. All of it reaches
    /// a surface while no gem writes the image.
    /// </summary>
    public static readonly ImageKey EnvironmentVisibility = Create(
        "Environment visibility",
        GpuFormat.R16G16B16A16Sfloat,
        Vector4.One
    );

    /// <summary>
    /// The ambient light of the surface, which replaces the renderer's own by a weight: in red, green and blue the
    /// light in nits times the weight, and in alpha the part of the renderer's own light that stays, 1 minus the
    /// weight. A gem writes it. The renderer's own light holds while no gem writes it.
    /// </summary>
    public static readonly ImageKey AmbientLight = Create(
        "Ambient light",
        GpuFormat.R16G16B16A16Sfloat,
        new(0, 0, 0, 1)
    );

    /// <summary>
    /// The floor of the ambient light of the surface, which the ambient occlusion darkens: in red, green and blue the
    /// floor in nits, and in alpha the weight that moves the renderer's own floor towards the larger of the two. A gem
    /// writes it. The renderer's own floor holds while no gem writes it.
    /// </summary>
    public static readonly ImageKey AmbientFloor = Create("Ambient floor", GpuFormat.R16G16B16A16Sfloat, Vector4.Zero);

    /// <summary>
    /// The part of the directional light that reaches the surface, from 0 to 1, in red. A gem writes it. All of
    /// the light reaches a surface while no gem writes it.
    /// </summary>
    public static readonly ImageKey DirectionalVisibility = Create(
        "Directional visibility",
        GpuFormat.R8Unorm,
        Vector4.One
    );

    /// <summary>
    /// The part of the light of each shadowed point, spot or rect light that reaches the surface, from 0 to 1, a
    /// channel for each of the first four whose range holds the surface, in the order of the world's lights
    /// (<c>DeferredRendering/LightVisibility.slang</c>). A gem writes it. All of the light reaches a surface while no
    /// gem writes it.
    /// </summary>
    public static readonly ImageKey LocalLightVisibility = Create(
        "Local light visibility",
        GpuFormat.R8G8B8A8Unorm,
        Vector4.One
    );

    /// <summary>
    /// The occlusion of the surface: in red, green and blue the direction in the world along which the
    /// unoccluded light comes in, not normalized, and in alpha the part of the ambient light that reaches the surface,
    /// from 0 to 1. A gem writes it. Nothing occludes a surface while no gem writes it, and a direction
    /// of 0 is the surface's normal.
    /// </summary>
    public static readonly ImageKey SurfaceOcclusion = Create(
        "Surface occlusion",
        GpuFormat.R16G16B16A16Sfloat,
        new Vector4(0, 0, 0, 1)
    );

    /// <summary>
    /// A key of an image with a layer for the opaque surfaces and one for each of the transparency's layers.
    /// </summary>
    private static ImageKey Create(string name, GpuFormat format, Vector4 value) =>
        new(name, format, value) { Layers = Layers };
}
