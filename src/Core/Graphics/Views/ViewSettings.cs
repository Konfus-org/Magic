using System.Drawing;
using Magic.Projects;

namespace Magic.Graphics.Views;

/// <summary>
/// The size that the world draws at, and the camera's exposure, which the renderer reads. Game thread.
/// </summary>
public sealed class ViewSettings : ISettings<ViewSettings>
{
    /// <inheritdoc/>
    public static SettingsKeys Keys { get; } = new("Rendering");

    /// <summary>
    /// The size that the world draws at, in pixels. At 0 0, it is the size of the picture. With the upscaling on, the
    /// world draws at the largest size of the picture's shape that fits in it, and the picture is the size of the
    /// upscaling. With the upscaling off, the picture has this size.
    /// </summary>
    public Size Resolution { get; set; } = new(1920, 1080);

    /// <summary>
    /// The camera's exposure value at ISO 100, as Bevy's <c>Exposure</c>. 9.7 matches Blender's default exposure.
    /// </summary>
    public float Exposure { get; set; } = 9.7f;
}
