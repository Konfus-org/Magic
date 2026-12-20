using System.Drawing;
using Magic.Graphics.Api;
using Magic.Graphics.Steps;
using Magic.Media;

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

    /// <summary>
    /// The view's part of the window; empty for a view of a render texture.
    /// </summary>
    public required Rectangle Section { get; init; }

    /// <summary>
    /// The render texture asset that the view draws into, or none for a view of the window.
    /// </summary>
    /// <remarks>
    /// A gem compares it with the handle of an asset path, for example to send the picture of one camera target.
    /// </remarks>
    public AssetHandle<RenderTexture> Target { get; init; }

    /// <summary>
    /// The render texture that the view draws into, or none for a view of the window.
    /// </summary>
    public required GpuTexture RenderTexture { get; init; }

    public required Size Size { get; init; }

    public required Size OutputSize { get; init; }

    /// <summary>
    /// The view's row, as <c>View/View.slang</c>'s <c>GpuView</c>.
    /// </summary>
    public required GpuBuffer Row { get; init; }

    /// <summary>
    /// The depth, reversed: 1 at the near plane and 0 at infinity. The renderer's prepass draws it.
    /// </summary>
    public required GpuTexture Depth { get; init; }

    public required ViewMatrices Matrices { get; init; }

    /// <summary>
    /// The camera's exposure: what the light is multiplied by, as Bevy's <c>Exposure::exposure</c>.
    /// </summary>
    public required float Exposure { get; init; }

    public required uint FrameCount { get; init; }

    /// <summary>
    /// For a <see cref="CaptureView"/>, the index of the camera's view whose light, and whose shadow maps of the point,
    /// spot and rect lights, it uses; it fits its own cascade of the sun. Null for the view of a camera.
    /// </summary>
    /// <remarks>
    /// A step that makes sense only for a picture that someone sees, such as a resolve, a post effect or a reflection
    /// of the screen, does nothing for a capture view, and a step that keeps a map around the camera gives it the map
    /// of that view.
    /// </remarks>
    public int? CaptureOf { get; init; }
}
