using System.Numerics;

namespace Magic.Graphics.Views;

/// <summary>
/// The matrices of a view, with row vectors as System.Numerics has them.
/// </summary>
/// <remarks>
/// The projection is reversed and has no far plane.
/// </remarks>
/// <param name="ViewFromWorld">The world to the camera, which looks along its +Z.</param>
/// <param name="WorldFromView">The camera to the world.</param>
/// <param name="ClipFromView">The projection, without the jitter.</param>
/// <param name="ClipFromWorld">The world to the clip space, without the jitter.</param>
/// <param name="Position">The camera's position in the world.</param>
/// <param name="Near">Metres from the camera to its near plane.</param>
/// <param name="VerticalFieldOfView">The vertical field of view, in radians.</param>
/// <param name="Jitter">The sub-pixel offset of this frame's projection, in pixels.</param>
public readonly record struct ViewMatrices(
    Matrix4x4 ViewFromWorld,
    Matrix4x4 WorldFromView,
    Matrix4x4 ClipFromView,
    Matrix4x4 ClipFromWorld,
    Vector3 Position,
    float Near,
    float VerticalFieldOfView,
    Vector2 Jitter
)
{
    /// <summary>
    /// Bevy's <c>perspective_infinite_reverse_rh</c> in Magic's left-handed space, with row vectors: depth is 1 at the
    /// near plane and 0 at infinity.
    /// </summary>
    /// <remarks>
    /// Source: Bevy v0.20.1 (https://github.com/bevyengine/bevy).
    /// </remarks>
    /// <param name="verticalFieldOfView">The vertical field of view, in radians.</param>
    /// <param name="aspectRatio">The width divided by the height.</param>
    /// <param name="near">Metres from the eye to the near plane.</param>
    public static Matrix4x4 CreatePerspectiveInfiniteReverse(float verticalFieldOfView, float aspectRatio, float near)
    {
        float f = 1 / MathF.Tan(0.5f * verticalFieldOfView);

        return new Matrix4x4(f / aspectRatio, 0, 0, 0, 0, f, 0, 0, 0, 0, 0, 1, 0, 0, near, 0);
    }
}
