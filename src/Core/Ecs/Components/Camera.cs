using System.Drawing;
using Magic.Media;

namespace Magic.Ecs.Components;

/// <summary>
/// A part of the window a camera draws into: all of it, a half, or a quarter.
/// </summary>
public enum ScreenSection : byte
{
    Full,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    Top,
    Bottom,
    Left,
    Right,
}

/// <summary>
/// A perspective camera that looks along the +Z of its entity and draws into its <see cref="Target"/>.
/// </summary>
/// <remarks>
/// A new one has a 60 degree field of view, sees from 5 cm away, has no far limit, and draws into the whole window.
/// </remarks>
public record struct Camera : IComponent
{
    public CameraTarget Target;

    /// <summary>
    /// The vertical field of view, in degrees.
    /// </summary>
    public float FieldOfView = 60;

    /// <summary>
    /// Metres from the camera to the nearest it sees.
    /// </summary>
    public float Near = 0.05f;

    /// <summary>
    /// Metres from the camera to the farthest it sees: by default no limit, so nothing is cut off for being far away.
    /// </summary>
    public float Far = float.PositiveInfinity;

    public Camera() { }

    public readonly void AddHandles(ISet<ulong> ids) => Target.Texture.AddTo(ids);
}

/// <summary>
/// What a <see cref="Camera"/> draws into: one <see cref="Section"/> of the window, or a render texture.
/// </summary>
/// <remarks>
/// The part that draws the camera changes it into a render target. The GPU never sees it.
/// </remarks>
public record struct CameraTarget
{
    /// <summary>
    /// A render texture to draw into, whole; none draws into the window.
    /// </summary>
    public AssetHandle<RenderTexture> Texture;

    /// <summary>
    /// The part of the window to draw into.
    /// </summary>
    /// <remarks>
    /// Split screen is cameras with different sections. A render texture ignores it.
    /// </remarks>
    public ScreenSection Section;

    public readonly bool IsWindow => Texture == AssetHandle<RenderTexture>.None;

    /// <summary>
    /// The pixels that the <see cref="Section"/> covers of a window of the size <paramref name="window"/>, from its top
    /// left.
    /// </summary>
    public readonly Rectangle GetWindowPart(Size window)
    {
        int halfWidth = window.Width / 2;
        int halfHeight = window.Height / 2;
        int restWidth = window.Width - halfWidth;
        int restHeight = window.Height - halfHeight;

        return Section switch
        {
            ScreenSection.TopLeft => new Rectangle(0, 0, halfWidth, halfHeight),
            ScreenSection.TopRight => new Rectangle(halfWidth, 0, restWidth, halfHeight),
            ScreenSection.BottomLeft => new Rectangle(0, halfHeight, halfWidth, restHeight),
            ScreenSection.BottomRight => new Rectangle(halfWidth, halfHeight, restWidth, restHeight),
            ScreenSection.Top => new Rectangle(0, 0, window.Width, halfHeight),
            ScreenSection.Bottom => new Rectangle(0, halfHeight, window.Width, restHeight),
            ScreenSection.Left => new Rectangle(0, 0, halfWidth, window.Height),
            ScreenSection.Right => new Rectangle(halfWidth, 0, restWidth, window.Height),
            ScreenSection.Full => new Rectangle(Point.Empty, window),
            _ => new Rectangle(Point.Empty, window),
        };
    }
}
