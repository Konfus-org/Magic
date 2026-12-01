using System.ComponentModel;
using Magic.Configuration;

namespace Magic.MeshTiles;

/// <summary>
/// The size of the tiles that a large static mesh is cut into.
/// </summary>
[Category("MeshTiles")]
public sealed class MeshTilesSettings : ISettings
{
    /// <summary>
    /// The tiles along each side of a domain's chunk, so a tile is the chunk's size over this: 4 makes tiles of 32 m.
    /// A mesh that fits in one tile is not cut.
    /// </summary>
    public int TilesPerChunk { get; set; } = 4;
}
