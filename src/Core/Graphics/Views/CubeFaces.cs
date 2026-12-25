using System.Numerics;

namespace Magic.Graphics.Views;

/// <summary>
/// The faces of a cube that a view looks out of, in the order +X, -X, +Y, -Y, +Z, -Z.
/// </summary>
/// <remarks>
/// The faces turn as Bevy's <c>CUBE_MAP_FACES</c> of <c>crates/bevy_camera/src/primitives.rs</c> with
/// <c>Transform::looking_at</c>, Bevy v0.20.1
/// (https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_camera/src/primitives.rs), MIT or Apache-2.0,
/// used under MIT. Magic is left-handed with +Z forward, so the targets and the ups have z turned around, which makes
/// Bevy's "+z (with left-handed conventions)" face Magic's +Z.
/// </remarks>
public static class CubeFaces
{
    /// <summary>
    /// The number of faces of a cube.
    /// </summary>
    public const int Count = 6;

    // The rotation of a view that looks out of each face. Each row is the world direction of the view's x, y and z.
    private static readonly Matrix4x4[] _rotations =
    [
        CreateRotation(-Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX),
        CreateRotation(Vector3.UnitZ, Vector3.UnitY, -Vector3.UnitX),
        CreateRotation(Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY),
        CreateRotation(Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitY),
        Matrix4x4.Identity,
        CreateRotation(-Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ),
    ];

    /// <summary>
    /// The rotation of a view that looks out of <paramref name="face"/>, with row vectors: the view looks along its
    /// +Z.
    /// </summary>
    public static Matrix4x4 GetRotation(int face) => _rotations[face];

    private static Matrix4x4 CreateRotation(Vector3 x, Vector3 y, Vector3 z) =>
        new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
}
