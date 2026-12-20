using System.ComponentModel;
using System.Drawing;
using Magic.Projects;

namespace Magic.Graphics.Views;

/// <summary>
/// The size of each view's picture, and the camera's exposure, which the renderer reads. Game thread.
/// </summary>
[Category("View")]
public sealed class ViewSettings : ISettings
{
    /// <summary>
    /// The size of the picture in pixels. At 0 0, it is the size of the window, or 1280 by 720 without a window.
    /// </summary>
    public Size Resolution { get; set; }

    /// <summary>
    /// The part of the picture's size that the world draws at, 0 to 1, when a gem that upscales asks for none. At 0,
    /// it is the largest size that fits in 1920 by 1080.
    /// </summary>
    public float RenderScale { get; set; } = 1;

    /// <summary>
    /// The camera's exposure value at ISO 100, as Bevy's <c>Exposure</c>. 9.7 matches Blender's default exposure.
    /// </summary>
    public float Exposure { get; set; } = 9.7f;

    /// <summary>
    /// The size of the picture of the views that draw into the window, whose drawn area is <paramref name="window"/>:
    /// <see cref="Resolution"/> when it is set, else the window's size, else 1280 by 720 for a run with no window.
    /// </summary>
    public Size GetWindowPictureSize(Size? window) =>
        Resolution is { Width: > 0, Height: > 0 } ? Resolution : window ?? new Size(1280, 720);
}
