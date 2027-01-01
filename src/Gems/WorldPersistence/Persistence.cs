using System.Collections.Immutable;
using System.Linq;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.WorldPersistence;

// Keeps the world: a save holds each loaded domain with how its entities differ from its file, and the entities of no
// domain. So a save is small, and a file that changed after the save still gives the entities what is new in it.
internal sealed class Persistence(SaveSerializer serializer, ComponentTypes types, Threads threads, Log log)
    : IWorldPersistence
{
    public Result<byte[]> Save(World world)
    {
        IEcs ecs = world.Entities;
        HashSet<Entity> placed = [];
        ImmutableArray<SavedDomain>.Builder domains = ImmutableArray.CreateBuilder<SavedDomain>();
        foreach (LoadedDomain domain in world.Domains)
        {
            ImmutableArray<ImmutableArray<IComponent>> file = Placement.GetEntities(
                domain.Parts,
                new Transform { Position = domain.Position }
            );
            Dictionary<int, EntityChange> changed = [];
            ImmutableArray<int>.Builder gone = ImmutableArray.CreateBuilder<int>();
            for (int i = 0; i < domain.Entities.Length; i++)
            {
                Entity entity = domain.Entities[i];
                if (!ecs.IsAlive(entity))
                {
                    gone.Add(i);

                    continue;
                }

                placed.Add(entity);
                if (Compare(new EntityComponentCollection(file[i]), Copy(ecs, entity)) is { } change)
                    changed[i] = change;
            }

            domains.Add(new SavedDomain(domain.Asset, domain.Position, changed, gone.ToImmutable()));
        }

        ImmutableArray<EntityComponentCollection> made =
        [
            .. ListEntities(ecs).Where(entity => !placed.Contains(entity)).Select(entity => Copy(ecs, entity)),
        ];

        AssetHandle<Realm> realm = world.Realm?.Asset ?? AssetHandle<Realm>.None;

        return serializer.Write(new SaveData(realm, domains.ToImmutable(), made, world.IsPaused, world.TimeScale));
    }

    public async Task<Result> RestoreAsync(
        World world,
        byte[] bytes,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        Result<SaveData> read = serializer.Read(bytes);
        if (!read.Ok)
            return Result.Failure(read.Error);

        SaveData saved = read.Value;
        IEcs ecs = world.Entities;
        await threads.Enter(EngineThread.Game);
        world.UnloadAll();
        ecs.DestroyMany([.. ListEntities(ecs)]);
        if (saved.Realm != AssetHandle<Realm>.None)
        {
            Result opened = await world.OpenAsync(saved.Realm, progress, cancel).ConfigureAwait(false);
            if (!opened.Ok)
                log.Error($"The save goes without its realm, which did not open: {opened.Error}");
        }

        // All the loads run at the same time, so the domains arrive in one frame or two. A domain that the realm
        // loaded is the one that the world gives here.
        Task<Result<LoadedDomain>>[] loads =
        [
            .. saved.Domains.Select(domain => world.LoadAsync(domain.Asset, domain.Position, progress, cancel)),
        ];
        for (int i = 0; i < loads.Length; i++)
        {
            Result<LoadedDomain> loaded = await loads[i].ConfigureAwait(false);
            await threads.Enter(EngineThread.Game);
            if (loaded.Ok)
                Apply(ecs, loaded.Value.Entities, saved.Domains[i]);
            else
                log.Error($"The save goes without a domain that did not load: {loaded.Error}");
        }

        ImmutableArray<ImmutableArray<IComponent>> made =
        [
            .. saved.Made.Select(components => components.ToImmutableArray()),
        ];
        ecs.CreateMany(made.AsSpan(), new Entity[made.Length]);
        world.IsPaused = saved.IsPaused;
        world.TimeScale = saved.TimeScale;
        log.Info($"Put the world back: {saved.Domains.Length} domains and {made.Length} entities of no domain.");

        return Result.Success();
    }

    // What differs from the file in the entity now, or null when nothing does. A component is the same when its type
    // says it is equal.
    private static EntityChange? Compare(EntityComponentCollection file, EntityComponentCollection now)
    {
        List<IComponent> set = [];
        foreach (IComponent component in now)
        {
            if (!file.TryGet(component.GetType(), out IComponent? before) || !before.Equals(component))
                set.Add(component);
        }

        ImmutableArray<Type> removed = [.. file.Types.Where(type => !now.Has(type))];

        return set.Count == 0 && removed.IsEmpty ? null : new EntityChange(new EntityComponentCollection(set), removed);
    }

    private static EntityComponentCollection Copy(IEcs ecs, Entity entity) => new(ecs.GetComponents(entity));

    // A copy of the list of every entity, as a change of the entities must not run inside a query.
    private static List<Entity> ListEntities(IEcs ecs)
    {
        List<Entity> entities = [];
        foreach (EcsChunk chunk in ecs.Query())
        {
            entities.AddRange(chunk.Entities);
        }

        return entities;
    }

    // Makes the changes of the save on the entities that the file of the domain made. A change of an entity that the
    // file no longer makes is skipped.
    private void Apply(IEcs ecs, ImmutableArray<Entity> entities, SavedDomain saved)
    {
        foreach ((int index, EntityChange change) in saved.Changed)
        {
            if (index >= entities.Length)
                continue;

            ecs.Set(entities[index], [.. change.Set]);
            foreach (Type removed in change.Removed)
            {
                if (types.Find(removed) is { Ok: true, Value: { } type })
                    type.Visit(new Remover(ecs, entities[index]));
            }
        }

        ecs.DestroyMany([.. saved.Gone.Where(index => index < entities.Length).Select(index => entities[index])]);
    }

    // Takes a component off an entity, for a type that is known only at run time.
    private sealed class Remover(IEcs ecs, Entity entity) : IComponentVisitor<bool>
    {
        public bool Visit<T>()
            where T : unmanaged, IComponent
        {
            ecs.Remove<T>(entity);

            return true;
        }
    }
}
