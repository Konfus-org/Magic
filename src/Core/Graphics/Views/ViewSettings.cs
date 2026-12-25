using System.Drawing;

namespace Magic.Graphics.Views;

/// <summary>
/// The size that the world draws at, and the camera's exposure, which the renderer reads.
/// </summary>
/// <remarks>
/// Game thread.
/// </remarks>
public sealed class ViewSettings
{
    /// <summary>
    /// The size that the world draws at, in pixels.
    /// </summary>
    /// <remarks>
    /// At 0 0, it is the size of the picture. With the upscaling on, the world draws at the largest size of the
    /// picture's shape that fits in it, and the picture is the size of the upscaling. With the upscaling off, the
    /// picture has this size.
    /// </remarks>
    public Size Resolution { get; set; } = new(1920, 1080);

    /// <summary>
    /// The camera's exposure value at ISO 100.
    /// </summary>
    /// <remarks>
    /// It is the exposure value of the <c>Exposure</c> of Bevy v0.20.1 (https://github.com/bevyengine/bevy). 9.7
    /// matches Blender's default exposure.
    /// </remarks>
    public float Exposure { get; set; } = 9.7f;
}
