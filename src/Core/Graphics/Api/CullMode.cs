namespace Magic.Graphics.Api;

/// <summary>
/// Which faces of a triangle a draw skips.
/// </summary>
/// <remarks>
/// Triangles are clockwise from outside (<see cref="Media.Model"/>).
/// </remarks>
public enum CullMode : byte
{
    None,
    Back,
}
