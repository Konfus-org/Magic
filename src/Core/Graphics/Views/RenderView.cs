using System.Drawing;
using Magic.Graphics.Api;
using Magic.Graphics.Features;

namespace Magic.Graphics.Views;

/// <summary>
/// One view of the frame, which Core makes for each camera: its depth, its row and its matrices.
/// </summary>
/// <remarks>
/// The world draws at <see cref="Size"/>. The view's picture goes out at <see cref="OutputSize"/>, which a gem that
/// upscales takes it to. Its handles are good for the frame that it was made in.
/// </remarks>
public readonly record struct RenderView
{
    /// <summary>
    /// Which view it is, as <see cref="RenderFrame.View"/>.
    /// </summary>
    public required int Index { get; init; }

    public required Size Size { get; init; }

    public required Size OutputSize { get; init; }

    /// <summary>
    /// The view's row, as <c>View/View.slang</c>'s <c>GpuView</c>.
    /// </summary>
    public required GpuBuffer Row { get; init; }

    /// <summary>
    /// The depth, reversed: 1 at the near plane and 0 at infinity.
    /// </summary>
    /// <remarks>
    /// The renderer's prepass draws it.
    /// </remarks>
    public required GpuTexture Depth { get; init; }

    public required ViewMatrices Matrices { get; init; }

    /// <summary>
    /// The camera's exposure: what the light is multiplied by, as Bevy's <c>Exposure::exposure</c>.
    /// </summary>
    /// <remarks>
    /// Source: Bevy v0.20.1 (https://github.com/bevyengine/bevy).
    /// </remarks>
    public required float Exposure { get; init; }

    public required uint FrameIndex { get; init; }

    /// <summary>
    /// The render texture that the view draws into, or none for a view of the window.
    /// </summary>
    public required GpuTexture RenderTexture { get; init; }

    /// <summary>
    /// The view's section of the window; empty for a view of a render texture.
    /// </summary>
    public required Rectangle Section { get; init; }

    /// <summary>
    /// For a <see cref="CaptureView"/>, the index of the camera's view whose light, and whose shadow maps of the point,
    /// spot and rect lights, it uses; it fits its own cascade of the sun.
    /// </summary>
    /// <remarks>
    /// It is null for the view of a camera. A feature that makes sense only for a picture that someone sees, such as a
    /// resolve, a post effect or a reflection of the screen, does nothing for a capture view, and a feature that keeps
    /// a map around the camera gives it the map of that view.
    /// </remarks>
    public int? CaptureOf { get; init; }
}
