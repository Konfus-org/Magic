using System.ComponentModel;
using System.Drawing;
using Magic.Projects;

namespace Magic.Graphics.Views;

/// <summary>
/// The size of each view's picture, the camera's exposure, which the renderer reads, and the far end of the depth
/// debug view. Game thread.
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
    public float Ev100 { get; set; } = 9.7f;

    /// <summary>
    /// Metres at which the <c>Output.Depth</c> debug view turns black.
    /// </summary>
    public float DepthViewFar { get; set; } = 100;
}
