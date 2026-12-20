using Magic.Graphics.Output;

namespace Magic.DeferredRendering;

/// <summary>
/// The debug views of the deferred renderer, which the gem registers with Core's <see cref="DebugViews"/>: the parts
/// of a surface and the light of a white surface, which the shading draws,
/// the layer count, which the transparency's own pass draws, and the motion of the prepass.
/// </summary>
/// <remarks>
/// The shading draws a view in place of the light, through the <c>DebugView</c> of the shader's
/// <c>ShadingConstants</c>. A view of light goes through the post effects as the picture does; any other view shows
/// as it is. Other gems register the views of the images that they write (<see cref="SurfaceDebugView"/>).
/// </remarks>
internal static class DeferredDebugViews
{
    /// <summary>
    /// The view of the prepass motion, which the output shows from the G-buffer.
    /// </summary>
    public static readonly DebugView Motion = new("The motion of each pixel.");

    /// <summary>
    /// The view of the layer count, which the transparency draws into the lit picture.
    /// </summary>
    public static readonly DebugView LayerCount = new(
        "The transparency layers of each pixel: black for none, green for one, red for two."
    );

    /// <summary>
    /// Each of the views, which the gem registers.
    /// </summary>
    public static readonly DebugView[] Views =
    [
        CreateShaded(SurfaceDebugView.Albedo, OutputMode.Display, "The base colour of each surface."),
        CreateShaded(
            SurfaceDebugView.Normal,
            OutputMode.RawValue,
            "The normal that lights each surface, each axis from -1 to 1 as 0 to 1."
        ),
        CreateShaded(SurfaceDebugView.Roughness, OutputMode.RawValue, "The perceptual roughness."),
        CreateShaded(SurfaceDebugView.Metalness, OutputMode.RawValue, "The metalness."),
        CreateShaded(
            SurfaceDebugView.Occlusion,
            OutputMode.RawValue,
            "The occlusion of the light that does not come straight from a light: the least of the ambient occlusion and the material's."
        ),
        CreateShaded(
            SurfaceDebugView.IndirectDiffuse,
            null,
            "What a white diffuse surface reflects of the light that reaches it indirectly, in nits."
        ),
        CreateShaded(SurfaceDebugView.Emissive, OutputMode.Display, "The light that each surface gives off."),
        CreateShaded(
            SurfaceDebugView.LightingOnly,
            null,
            "All the light that a white, rough, non-metal surface reflects, in nits."
        ),
        Motion,
        LayerCount,
    ];

    /// <summary>
    /// A view that the shading draws.
    /// </summary>
    private static SurfaceDebugView CreateShaded(uint shaderView, OutputMode? mode, string summary) =>
        new(summary, shaderView, mode);
}
