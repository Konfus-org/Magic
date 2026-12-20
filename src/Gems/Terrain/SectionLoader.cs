using System.Collections.Immutable;
using System.Linq;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Terrain;

/// <summary>
/// Gives each entity with a <see cref="Terrain"/> the section of its source whose corner is its chunk's.
/// </summary>
/// <remarks>
/// The sections are generated assets of the source (<see cref="Sections"/>): the first load of one makes and caches it,
/// and each later load reads the cache. The model of a section is its full model: the culling of the levels of detail
/// picks each mesh's level from its distance. As a domain arrives, under the cover, the gem gives each entity its model
/// and waits for the models to load.
/// </remarks>
public sealed class SectionLoader : Disposable, IGem, IHookIntoDomainLoading
{
    private readonly Assets _assets;

    private readonly World _world;

    private readonly Threads _threads;

    private readonly Sections _generator = new();

    /// <summary>
    /// The section of each terrain entity's place, from the read of its domain. Any thread: lock it.
    /// </summary>
    private readonly Dictionary<SectionKey, Section> _sections = [];

    /// <summary>
    /// Stops the loads when the gem goes.
    /// </summary>
    private readonly CancellationTokenSource _stop = new();

    public SectionLoader(Assets assets, World world, Threads threads)
    {
        _assets = assets;
        _world = world;
        _threads = threads;
        Track(assets.Register(_generator));
        Track(() =>
        {
            _stop.Cancel();
            _stop.Dispose();
        });
    }

    public async Task OnDomainReadAsync(ImmutableArray<ImmutableArray<IComponent>> entities, CancellationToken cancel)
    {
        Dictionary<AssetHandle<Domain>, (float Size, Dictionary<AssetHandle<Prefab>, Chunk> Chunks)> domains = [];
        // The sections of the domains that left are dropped, and those that this read names stay. This happens before
        // the first await: the world runs its unload hooks more than once while this read still loads, so a set that
        // they fill and clear would drop the sections that this read makes.
        HashSet<SectionKey> read = [];
        foreach (ImmutableArray<IComponent> components in entities)
        {
            if (GetTerrain(components) is { } named)
                read.Add(new SectionKey(named.Owner.Domain, named.Owner.Prefab, named.Terrain));
        }

        lock (_sections)
        {
            foreach (SectionKey key in _sections.Keys.Where(key => !read.Contains(key)).ToList())
            {
                _sections.Remove(key);
            }
        }

        foreach (ImmutableArray<IComponent> components in entities)
        {
            if (GetTerrain(components) is not { } found)
                continue;

            SectionKey key = new(found.Owner.Domain, found.Owner.Prefab, found.Terrain);
            lock (_sections)
            {
                if (_sections.ContainsKey(key))
                    continue;
            }

            if (
                !domains.TryGetValue(key.Domain, out (float Size, Dictionary<AssetHandle<Prefab>, Chunk> Chunks) domain)
            )
            {
                Result<Domain> loaded = await _assets.LoadAsync(key.Domain, null, cancel).ConfigureAwait(false);
                if (!loaded.Ok)
                    continue;

                domain = (loaded.Value.ChunkSize, loaded.Value.Chunks.ToDictionary(chunk => chunk.Prefab));
                domains[key.Domain] = domain;
            }

            if (!domain.Chunks.TryGetValue(key.Prefab, out Chunk chunk))
            {
                Log.Error(
                    $"A terrain entity of {_assets.GetPath(key.Prefab)} is in no chunk of its domain, so it draws "
                        + "no terrain."
                );

                continue;
            }

            int span = key.Terrain.Chunks;
            if (span < 1 || chunk.X % span != 0 || chunk.Y != 0 || chunk.Z % span != 0)
            {
                Log.Error(
                    $"A terrain entity of {_assets.GetPath(key.Prefab)} spans {span} chunks: that must be 1 or more, "
                        + "and the entity must be in a chunk at height 0 whose x and z are multiples of it. It draws "
                        + "no terrain."
                );

                continue;
            }

            float size = domain.Size * span;
            string name = Sections.GetName(size, chunk.X / span, chunk.Z / span);
            AssetHandle<Model> full = _assets.GetGenerated<Model, Model>(key.Terrain.Source, _generator.Tag, name);
            if (full == AssetHandle<Model>.None)
            {
                Log.Error(
                    $"The source of a terrain entity of {_assets.GetPath(key.Prefab)}, "
                        + $"{_assets.GetPath(key.Terrain.Source)}, has no tag {_generator.Tag} in its .meta, so it "
                        + "draws no terrain."
                );

                continue;
            }

            lock (_sections)
            {
                _sections[key] = new Section(full, size);
            }
        }
    }

    public async Task OnDomainArrivedAsync(CancellationToken cancel)
    {
        await _threads.Enter(EngineThread.Game);

        // The picks load together under the cover, until the settle limit or the gem's end. One that fails is logged,
        // and its entity draws no terrain.
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancel, _stop.Token);
        Result<Model>[] loads = await Task.WhenAll(Assign().Select(model => _assets.LoadAsync(model, null, stop.Token)))
            .ConfigureAwait(false);
        foreach (Result<Model> loaded in loads)
        {
            if (!loaded.Ok && !stop.IsCancellationRequested)
                Log.Error($"A terrain model did not load: {loaded.Error}");
        }
    }

    /// <summary>
    /// The terrain of an entity and the prefab that placed it; null for an entity with no terrain.
    /// </summary>
    private static (Terrain Terrain, Owner Owner)? GetTerrain(ImmutableArray<IComponent> components)
    {
        Terrain? terrain = null;
        Owner? owner = null;
        foreach (IComponent component in components)
        {
            if (component is Terrain held)
                terrain = held;
            else if (component is Owner placed)
                owner = placed;
        }

        return terrain is { } found && owner is { } by ? (found, by) : null;
    }

    /// <summary>
    /// Gives each terrain entity the full model of its section, and returns the models. Game thread.
    /// </summary>
    private HashSet<AssetHandle<Model>> Assign()
    {
        HashSet<AssetHandle<Model>> models = [];
        List<(Entity Entity, Renderer Renderer)> changes = [];
        foreach (EcsChunk<Terrain, Renderer> chunk in _world.Query<Terrain, Renderer>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Entity entity = chunk.Entities[i];
                if (!_world.Has<Owner>(entity))
                    continue;

                Owner owner = _world.Get<Owner>(entity);
                Section section;
                lock (_sections)
                {
                    if (!_sections.TryGetValue(new SectionKey(owner.Domain, owner.Prefab, chunk.First[i]), out section))
                        continue;
                }

                models.Add(section.Full);
                if (chunk.Second[i].Model != section.Full)
                    changes.Add((entity, chunk.Second[i] with { Model = section.Full }));
            }
        }

        foreach ((Entity entity, Renderer renderer) in changes)
        {
            _world.Set(entity, renderer);
        }

        return models;
    }

    /// <summary>
    /// A terrain in one chunk of a domain: which section it draws.
    /// </summary>
    private readonly record struct SectionKey(AssetHandle<Domain> Domain, AssetHandle<Prefab> Prefab, Terrain Terrain);

    /// <summary>
    /// The section of a terrain entity, and the metres of its sides.
    /// </summary>
    private readonly record struct Section(AssetHandle<Model> Full, float Size);
}
