using Magic.Assets;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.MeshTiles;

/// <summary>
/// The gem: it makes the <see cref="Tiler"/> that cuts each large static mesh into the tiles of its domain's grid as the
/// domain loads.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    public EntryPoint(MeshTilesSettings settings, AssetManager assets, World world, Threads threads)
    {
        Settings = settings;
        Tiler = new Tiler(settings, assets, world, threads);
        Track(Tiler);
    }

    /// <summary>
    /// The size of the tiles. Game thread.
    /// </summary>
    public MeshTilesSettings Settings { get; }

    /// <summary>
    /// Cuts the meshes and gives their entities the tiled models.
    /// </summary>
    public Tiler Tiler { get; }
}
