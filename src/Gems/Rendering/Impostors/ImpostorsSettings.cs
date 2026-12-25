namespace Magic.Impostors;

/// <summary>
/// Which meshes get an impostor.
/// </summary>
public sealed class ImpostorsSettings
{
    /// <summary>
    /// The instances that must draw a mesh before it gets an impostor, which costs three atlases of 8 views a side.
    /// </summary>
    /// <remarks>
    /// Magic's own value, with no source: below 64 draws the mesh's levels cost less than the atlases and the bake. A
    /// mesh that has its impostor keeps it when the value grows.
    /// </remarks>
    public int MinInstances { get; set; } = 64;
}
