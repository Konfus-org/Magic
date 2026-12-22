using System.Drawing;
using Magic.Projects;

namespace Magic.Graphics.Views;

/// <summary>
/// How the picture gets larger than the size that the world draws at (<see cref="ViewSettings.Resolution"/>), which
/// the renderer reads. Game thread.
/// </summary>
public sealed class UpscalingSettings : ISettings<UpscalingSettings>
{
    /// <inheritdoc/>
    public static SettingsKeys Keys { get; } = new("Rendering.Upscaling");

    /// <summary>
    /// Whether the picture is larger than the size that the world draws at. Off, the picture has that size. The window
    /// shows a picture of another size as large as fits with its shape.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The size of the picture in pixels, with the upscaling on. At 0 0, it is the size of the window, or 1280 by 720
    /// without a window.
    /// </summary>
    public Size To { get; set; }

    /// <summary>
    /// How the picture gets larger. Temporal makes a picture of the size of the upscaling from the frames before.
    /// Linear and Nearest keep the picture at the size that the world draws at, and the window makes it larger: soft
    /// with Linear, in hard pixels with Nearest.
    /// </summary>
    public UpscalingFilter Filter { get; set; }

    /// <summary>
    /// The size of the picture of the views that draw into the window, whose drawn area is <paramref name="window"/>,
    /// and the part of it that the world draws at on each axis, more than 0 and at most 1.
    /// </summary>
    internal (Size Picture, float RenderScale) GetPictureSize(ViewSettings view, Size? window)
    {
        Size screen = window ?? new Size(1280, 720);
        Size target = Enabled && To is { Width: > 0, Height: > 0 } ? To : screen;
        Size drawn = view.Resolution;
        if (drawn is not { Width: > 0, Height: > 0 })
            return (target, 1);

        // The largest size of the target's shape that fits in the setting, so the world keeps its shape.
        float scale = Math.Min(1, Math.Min((float)drawn.Width / target.Width, (float)drawn.Height / target.Height));
        if (Enabled && Filter == UpscalingFilter.Temporal)
            return (target, scale);

        return (
            new Size(
                Math.Max((int)MathF.Round(target.Width * scale), 1),
                Math.Max((int)MathF.Round(target.Height * scale), 1)
            ),
            1
        );
    }
}
