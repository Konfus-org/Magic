using Magic.Graphics;

namespace Magic.DeferredRendering;

/// <summary>
/// The debug views of the deferred renderer, which the gem registers with Core's <see cref="DebugViews"/> under the owner
/// <c>DeferredRendering</c>: the parts of a surface and the light of a white surface, which the shading draws, and the
/// layer count, which the transparency's own pass draws.
/// </summary>
/// <remarks>
/// The shading draws a view in place of the light, through the <c>DebugView</c> of the shader's
/// <c>DrawConstants</c>. A view of light goes through the post effects as the picture does; any other view shows
/// as it is. Other gems register the views of the images that they write (<see cref="DebugView.Surface"/>).
/// </remarks>
internal static class DeferredDebugViews
{
    /// <summary>
    /// The owner of the views, the first part of each key.
    /// </summary>
    public const string Owner = "DeferredRendering";

    /// <summary>
    /// Each of the views, which the gem registers.
    /// </summary>
    public static readonly DebugView[] Views =
    [
        Shaded("Albedo", SurfaceDebugView.Albedo, SurfaceDebugKind.Surface, "The base colour of each surface."),
        Shaded(
            "Normal",
            SurfaceDebugView.Normal,
            SurfaceDebugKind.SurfaceValue,
            "The normal that lights each surface, each axis from -1 to 1 as 0 to 1."
        ),
        Shaded("Roughness", SurfaceDebugView.Roughness, SurfaceDebugKind.SurfaceValue, "The perceptual roughness."),
        Shaded("Metalness", SurfaceDebugView.Metalness, SurfaceDebugKind.SurfaceValue, "The metalness."),
        Shaded(
            "Occlusion",
            SurfaceDebugView.Occlusion,
            SurfaceDebugKind.SurfaceValue,
            "The occlusion of the light that does not come straight from a light: the least of the ambient occlusion and the material's."
        ),
        Shaded(
            "IndirectDiffuse",
            SurfaceDebugView.IndirectDiffuse,
            SurfaceDebugKind.Light,
            "What a white diffuse surface reflects of the light that reaches it indirectly, in nits."
        ),
        Shaded(
            "Emissive",
            SurfaceDebugView.Emissive,
            SurfaceDebugKind.Surface,
            "The light that each surface gives off."
        ),
        Shaded(
            "Unlit",
            SurfaceDebugView.Unlit,
            SurfaceDebugKind.Surface,
            "The base colour with the light that each surface gives off, with no other light."
        ),
        Shaded(
            "LightingOnly",
            SurfaceDebugView.LightingOnly,
            SurfaceDebugKind.Light,
            "All the light that a white, rough, non-metal surface reflects, in nits."
        ),
        new(Owner, "LayerCount", "The transparency layers of each pixel: black for none, green for one, red for two.")
        {
            Surface = new SurfaceDebugView(0, SurfaceDebugKind.Surface),
        },
    ];

    /// <summary>
    /// Whether <paramref name="shown"/> is the view of the layer count, the last of <see cref="Views"/>.
    /// </summary>
    public static bool IsLayerCount(DebugView? shown) => shown == Views[^1];

    /// <summary>
    /// A view that the shading draws.
    /// </summary>
    private static DebugView Shaded(string name, uint shaderView, SurfaceDebugKind kind, string summary) =>
        new(Owner, name, summary) { Surface = new SurfaceDebugView(shaderView, kind) };
}
