using Magic.Media;

namespace Magic.Graphics.Gpu;

/// <summary>
/// The geometry that a gem puts after one mesh on the GPU (<see cref="IExtraGeometry"/>).
/// </summary>
/// <param name="Vertices">The vertices after the mesh's own vertices.</param>
/// <param name="Indices">The indices after the mesh's own indices, three for each triangle, into the mesh's vertices
/// and then <paramref name="Vertices"/>.</param>
/// <param name="LevelCount">How many levels of detail <paramref name="Indices"/> hold, after the mesh's own indices:
/// each draws the mesh in a draw of its own. At most <see cref="Worlds.GpuWorld.MaxLevels"/> less 1.</param>
public readonly record struct ExtraGeometry(
    ReadOnlyMemory<Vertex> Vertices,
    ReadOnlyMemory<uint> Indices,
    int LevelCount
);
