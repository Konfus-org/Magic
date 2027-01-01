using Magic.Debugging;
using Magic.Ecs;
using Magic.Landscape.Resources.Components;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Worlds;

namespace Magic.Landscape;

/// <summary>
/// Gives each entity with a <see cref="Terrain"/> the section of its source whose corner is the entity's position.
/// </summary>
/// <remarks>
/// The sections are generated assets of the source (<see cref="Sections"/>): the first load of one makes and caches it,
/// and each later load reads the cache. The model of a section is its full model: the culling of the levels of detail
/// picks each mesh's level from its distance. Game thread.
/// </remarks>
internal sealed class SectionLoader(Assets assets, World world, Log log)
{
    // The model of each section that an entity asked for; none for a section that cannot be made.
    private readonly Dictionary<SectionKey, AssetHandle<Model>> _sections = [];

    private readonly List<(Entity Entity, Renderer Renderer)> _changes = [];

    /// <summary>
    /// Gives each terrain entity the model of its section, when it does not have it.
    /// </summary>
    public void Update(in Frame _)
    {
        foreach (EcsChunk<Terrain, Renderer> chunk in world.Entities.Query<Terrain, Renderer>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Entity entity = chunk.Entities[i];
                if (!world.Entities.Has<Transform>(entity))
                    continue;

                AssetHandle<Model> section = GetSection(chunk.First[i], world.Entities.Get<Transform>(entity));
                if (section != AssetHandle<Model>.None && chunk.Second[i].Model != section)
                    _changes.Add((entity, chunk.Second[i] with { Model = section }));
            }
        }

        foreach ((Entity entity, Renderer renderer) in _changes)
        {
            world.Entities.Set(entity, renderer);
        }

        _changes.Clear();
    }

    // The model of the section whose corner is the position of the entity. An error is logged one time for each
    // section that cannot be made.
    private AssetHandle<Model> GetSection(in Terrain terrain, in Transform transform)
    {
        float size = terrain.Size;
        bool isSized = float.IsFinite(size) && size > 0;
        SectionKey key = new(
            terrain.Source,
            size,
            isSized ? (int)MathF.Round(transform.Position.X / size) : 0,
            isSized ? (int)MathF.Round(transform.Position.Z / size) : 0
        );
        if (_sections.TryGetValue(key, out AssetHandle<Model> section))
            return section;

        section = isSized
            ? assets.GetGenerated<Model, Model>(
                terrain.Source,
                Sections.TerrainTag,
                Sections.GetName(size, key.X, key.Z)
            )
            : AssetHandle<Model>.None;
        if (!isSized)
            log.Error($"A terrain entity has the size {size}, not a size above 0, so it draws no terrain.");
        else if (section == AssetHandle<Model>.None)
        {
            log.Error(
                $"The source of a terrain entity, {assets.GetPath(terrain.Source)}, has no tag {Sections.TerrainTag} "
                    + "in its .meta, so it draws no terrain."
            );
        }

        _sections[key] = section;

        return section;
    }

    // One section of a source: its size in metres, and its place counted in sections.
    private readonly record struct SectionKey(AssetHandle<Model> Source, float Size, int X, int Z);
}
