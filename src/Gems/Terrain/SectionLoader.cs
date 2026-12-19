using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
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
/// Gives each entity with a <see cref="Terrain"/> the section of its source whose corner is its chunk's, or the coarse
/// model of that section when the section is far from each camera.
/// </summary>
/// <remarks>
/// The sections are generated assets of the source (<see cref="Sections"/>), and their coarse models are generated
/// assets of the sections (<see cref="CoarseModels"/>): the first load of one makes and caches it, and each later load
/// reads the cache. A section may have the error that is one pixel at its distance from the nearest camera, rounded
/// down to a power of 2 metres. Under 1 metre it draws whole. Each <see cref="CheckSeconds"/> the gem picks again, and
/// gives a renderer whose pick changed its new model: Core draws the old one until the new one is on the GPU, and lets
/// the old one go. As a domain arrives, under the cover, the gem picks for each camera and waits for the picks to load.
/// </remarks>
public sealed class SectionLoader : Disposable, IGem, IHookIntoDomainLoading
{
    /// <summary>
    /// The seconds between two picks.
    /// </summary>
    private const double CheckSeconds = 0.5;

    /// <summary>
    /// The lines of the picture that an error of one pixel is measured on. // PROTO: the window's height is not read.
    /// </summary>
    private const float Lines = 1080;

    /// <summary>
    /// The metres of error of the coarsest model that a section may draw. The levels of detail end before it, so a
    /// coarser one would hold the same.
    /// </summary>
    private const float CoarsestError = 1024;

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

    private double _sinceCheck;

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

    public void Update(in Frame frame)
    {
        _sinceCheck += frame.AppDeltaSec;
        if (_sinceCheck < CheckSeconds)
            return;

        _sinceCheck = 0;
        Pick();
    }

    public async Task OnDomainReadAsync(ImmutableArray<ImmutableArray<IComponent>> entities, CancellationToken cancel)
    {
        Dictionary<Handle<Domain>, (float Size, Dictionary<Handle<Prefab>, Chunk> Chunks)> domains = [];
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

            if (!domains.TryGetValue(key.Domain, out (float Size, Dictionary<Handle<Prefab>, Chunk> Chunks) domain))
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
            Handle<Model> full = _assets.GetGenerated<Model, Model>(key.Terrain.Source, _generator.Tag, name);
            if (full == Handle<Model>.None)
            {
                Log.Error(
                    $"The source of a terrain entity of {_assets.GetPath(key.Prefab)}, "
                        + $"{_assets.GetPath(key.Terrain.Source)}, has no tag {_generator.Tag} in its .meta, so it "
                        + "draws no terrain."
                );

                continue;
            }

            // Each coarse model is named now, so a save that holds one loads it as its domain is read.
            for (float error = 1; error <= CoarsestError; error *= 2)
            {
                _ = _assets.GetGenerated<Model, Model>(full, CoarseModels.Tag, CoarseModels.GetName(error));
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
        Result<Model>[] loads = await Task.WhenAll(Pick().Select(model => _assets.LoadAsync(model, null, stop.Token)))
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
    /// Gives each terrain entity the model that its distance from the cameras picks, and returns the picks. Game
    /// thread.
    /// </summary>
    private HashSet<Handle<Model>> Pick()
    {
        HashSet<Handle<Model>> picked = [];
        List<(Vector3 Position, float ErrorPerMetre)> cameras = [];
        foreach (EcsChunk<Transform, Camera> chunk in _world.Query<Transform, Camera>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                float fieldOfView = float.DegreesToRadians(chunk.Second[i].FieldOfView);
                cameras.Add((chunk.First[i].Position, 2 * MathF.Tan(fieldOfView / 2) / Lines));
            }
        }

        // With no camera, nothing draws, so nothing changes.
        if (cameras.Count == 0)
            return picked;

        List<(Entity Entity, Renderer Renderer)> changes = [];
        foreach (EcsChunk<Terrain, Renderer> chunk in _world.Query<Terrain, Renderer>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Entity entity = chunk.Entities[i];
                if (!_world.Has<Owner>(entity) || !_world.Has<Transform>(entity))
                    continue;

                Owner owner = _world.Get<Owner>(entity);
                Section section;
                lock (_sections)
                {
                    if (!_sections.TryGetValue(new SectionKey(owner.Domain, owner.Prefab, chunk.First[i]), out section))
                        continue;
                }

                Handle<Model> model = GetPick(section, _world.Get<Transform>(entity).Position, cameras);
                picked.Add(model);
                if (chunk.Second[i].Model != model)
                    changes.Add((entity, chunk.Second[i] with { Model = model }));
            }
        }

        foreach ((Entity entity, Renderer renderer) in changes)
        {
            _world.Set(entity, renderer);
        }

        return picked;
    }

    /// <summary>
    /// The model of <paramref name="section"/>, whose corner is at <paramref name="corner"/>: its coarse model of the
    /// error that is one pixel at its distance from the nearest camera, rounded down to a power of 2 and no more than
    /// <see cref="CoarsestError"/>, or the section itself when that error is under 1 metre or its source makes no
    /// coarse model.
    /// </summary>
    private Handle<Model> GetPick(
        Section section,
        Vector3 corner,
        List<(Vector3 Position, float ErrorPerMetre)> cameras
    )
    {
        // The distance along the ground only, which is never more than the true distance, so the pick is never coarser.
        float error = float.PositiveInfinity;
        foreach ((Vector3 position, float errorPerMetre) in cameras)
        {
            float x = MathF.Max(MathF.Max(corner.X - position.X, position.X - (corner.X + section.Size)), 0);
            float z = MathF.Max(MathF.Max(corner.Z - position.Z, position.Z - (corner.Z + section.Size)), 0);
            error = MathF.Min(error, MathF.Sqrt((x * x) + (z * z)) * errorPerMetre);
        }

        if (error < 1)
            return section.Full;

        Handle<Model> coarse = _assets.GetGenerated<Model, Model>(
            section.Full,
            CoarseModels.Tag,
            CoarseModels.GetName(MathF.Min(MathF.Pow(2, MathF.Floor(MathF.Log2(error))), CoarsestError))
        );

        return coarse == Handle<Model>.None ? section.Full : coarse;
    }

    /// <summary>
    /// A terrain in one chunk of a domain: which section it draws.
    /// </summary>
    private readonly record struct SectionKey(Handle<Domain> Domain, Handle<Prefab> Prefab, Terrain Terrain);

    /// <summary>
    /// The section of a terrain entity, and the metres of its sides.
    /// </summary>
    private readonly record struct Section(Handle<Model> Full, float Size);
}
