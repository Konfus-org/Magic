using System.Numerics;

namespace Magic.Graphics.Views;

/// <summary>
/// The matrices of a view, with row vectors as System.Numerics has them. The projection is reversed and has no far
/// plane.
/// </summary>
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
);
