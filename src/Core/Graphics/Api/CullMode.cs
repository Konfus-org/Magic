namespace Magic.Graphics.Api;

/// <summary>
/// Which faces of a triangle a draw skips. Triangles are clockwise from outside (<see cref="Media.Model"/>).
/// </summary>
public enum CullMode : byte
{
    None,
    Back,
}
