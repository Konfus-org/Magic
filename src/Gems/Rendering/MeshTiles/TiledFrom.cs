using Magic.Assets;
using Magic.Ecs;

namespace Magic.MeshTiles;

/// <summary>
/// The model that a static entity's tiled model was cut from, which the <see cref="Tiler"/> gives the entity with its
/// tiles.
/// </summary>
/// <remarks>
/// A save holds it with the entity's renderer, whose model is the tiled one. The tiled model is registered in memory
/// only, so when a save loads, or the gems load again, the <see cref="Tiler"/> cuts this model again before the
/// renderer needs its tiles, and the cut gets the same id.
/// </remarks>
public record struct TiledFrom : IComponent
{
    public Handle<Model> Model;
}
