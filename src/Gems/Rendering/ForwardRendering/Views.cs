using System.Drawing;
using System.Numerics;
using Magic.Assets;
using Magic.Ecs.Components;

namespace Magic.ForwardRendering;

/// <summary>
/// A camera of the frame: where it is, how it projects, and what it draws into.
/// </summary>
internal readonly record struct ViewCamera(Transform Transform, Camera Camera);

/// <summary>
/// The matrices and the frustum of the views.
/// </summary>
/// <remarks>
/// The projection is Bevy's <c>perspective_infinite_reverse_rh</c> turned to Magic's left-handed space: depth is 1 at
/// the near plane and 0 at infinity, and the camera looks along +Z.
/// </remarks>
internal static class Views
{
    /// <summary>
    /// The projection for a vertical field of view of <paramref name="fieldOfView"/> radians, with row vectors.
    /// </summary>
    public static Matrix4x4 CreateProjection(float fieldOfView, float aspect, float near)
    {
        float f = 1 / MathF.Tan(fieldOfView * 0.5f);

        return new Matrix4x4(f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, 0, 1, 0, 0, near, 0);
    }

    /// <summary>
    /// Moves the projection by <paramref name="jitter"/> pixels on a target of <paramref name="size"/>: right and
    /// down for a positive offset.
    /// </summary>
    public static Matrix4x4 Jitter(Matrix4x4 clipFromView, Vector2 jitter, Size size)
    {
        // With row vectors, the third row multiplies the view z, which is the clip w: so this moves the NDC.
        clipFromView.M31 += 2 * jitter.X / size.Width;
        clipFromView.M32 -= 2 * jitter.Y / size.Height;

        return clipFromView;
    }

    /// <summary>
    /// The view from the world of a camera at <paramref name="transform"/>, which looks along its +Z, without scale.
    /// </summary>
    public static Matrix4x4 CreateViewFromWorld(in Transform transform)
    {
        Matrix4x4 worldFromView =
            Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(transform.Rotation))
            * Matrix4x4.CreateTranslation(transform.Position);
        Matrix4x4.Invert(worldFromView, out Matrix4x4 viewFromWorld);

        return viewFromWorld;
    }

    /// <summary>
    /// The planes of the frustum of <paramref name="clipFromWorld"/>, normalized, each facing in: left, right, bottom,
    /// top, near and far. With no far plane, the far plane is (0, 0, 0, 1), which holds every point.
    /// </summary>
    public static FrustumPlanes GetFrustum(in Matrix4x4 clipFromWorld) =>
        FrustumPlanes.FromClipFromWorld(clipFromWorld);

    /// <summary>
    /// The pixels of <paramref name="window"/> that <paramref name="section"/> covers.
    /// </summary>
    public static Rectangle GetSection(ScreenSection section, Size window)
    {
        int halfWidth = window.Width / 2;
        int halfHeight = window.Height / 2;

        return section switch
        {
            ScreenSection.TopLeft => new Rectangle(0, 0, halfWidth, halfHeight),
            ScreenSection.TopRight => new Rectangle(halfWidth, 0, window.Width - halfWidth, halfHeight),
            ScreenSection.BottomLeft => new Rectangle(0, halfHeight, halfWidth, window.Height - halfHeight),
            ScreenSection.BottomRight => new Rectangle(
                halfWidth,
                halfHeight,
                window.Width - halfWidth,
                window.Height - halfHeight
            ),
            ScreenSection.Top => new Rectangle(0, 0, window.Width, halfHeight),
            ScreenSection.Bottom => new Rectangle(0, halfHeight, window.Width, window.Height - halfHeight),
            ScreenSection.Left => new Rectangle(0, 0, halfWidth, window.Height),
            ScreenSection.Right => new Rectangle(halfWidth, 0, window.Width - halfWidth, window.Height),
            ScreenSection.Full => new Rectangle(Point.Empty, window),
            _ => new Rectangle(Point.Empty, window),
        };
    }

    /// <summary>
    /// Bevy's <c>Exposure::exposure</c>: what the light is multiplied by at <paramref name="ev100"/>.
    /// </summary>
    public static float GetExposure(float ev100) => MathF.Pow(2, -ev100) / 1.2f;

    /// <summary>
    /// Whether <paramref name="target"/> is a render texture, rather than the window.
    /// </summary>
    public static bool IsRenderTexture(in CameraTarget target) => target.Texture != Handle<RenderTexture>.None;
}
