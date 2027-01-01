using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Resources.Components;
using Magic.Utils;

namespace Magic.DomainImporter;

/// <summary>
/// Reads <c>.domain</c> files into <see cref="Domain"/>s, with each entity as a part.
/// </summary>
/// <remarks>
/// A part has its components, read as their types by id, its tags as a <see cref="Tags"/>, and the entities under
/// it, which include a domain that it places. A file is made from the domains that load as it is read, so it is read
/// again when one of them changes.
/// </remarks>
internal sealed class Importer(Assets assets, JsonFormat json, ComponentTypes types, TagNames tagNames, Log log)
    : IAssetImporter<Domain>
{
    // A file with at least this many top entities reads them in parallel.
    private const int ParallelFrom = 64;

    private const int ProgressSteps = 20;

    public ImmutableArray<string> Extensions { get; } = [".domain"];

    public int Version => 4;

    public async Task<Result<Domain>> ImportAsync(
        AssetFile file,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        Result<DomainFile> read = json.Read<DomainFile>(file.Bytes.Span);
        if (!read.Ok)
            return Result.Failure(read.Error);

        Result<Dictionary<ulong, Domain>> placed = await LoadPlacedAsync(read.Value.Entities, file, progress, cancel)
            .ConfigureAwait(false);
        if (!placed.Ok)
            return Result.Failure(placed.Error);

        // Telling how far the file's own top entities are, in coarse steps; a domain one places tells its own.
        string work = $"Reading {file.Path}";
        ImmutableArray<DomainFileEntity> entities = read.Value.Entities;
        int step = Math.Max(1, entities.Length / ProgressSteps);
        progress?.Report(new LoadProgress(work, 0, entities.Length));
        DomainPart[] parts = new DomainPart[entities.Length];
        string?[] errors = new string?[entities.Length];
        int done = 0;
        if (entities.Length >= ParallelFrom)
            Parallel.For(0, entities.Length, new ParallelOptions { CancellationToken = cancel }, ReadAt);
        else
        {
            for (int index = 0; index < entities.Length; index++)
            {
                ReadAt(index);
            }
        }

        // The first failure in the file's order, so the same file fails the same way.
        foreach (string? error in errors)
        {
            if (error is not null)
                return Result.Failure(error);
        }

        progress?.Report(new LoadProgress(work, entities.Length, entities.Length));

        return Result.Success(new Domain { Parts = [.. parts] });

        void ReadAt(int index)
        {
            Result<DomainPart> part = ReadPart(entities[index], file, placed.Value);
            if (part.Ok)
                parts[index] = part.Value;
            else
                errors[index] = part.Error;

            int count = Interlocked.Increment(ref done);
            if (count % step == 0)
                progress?.Report(new LoadProgress(work, count, entities.Length));
        }
    }

    private static void CollectPlaced(
        ImmutableArray<DomainFileEntity> entities,
        Dictionary<ulong, AssetHandle<Domain>> handles
    )
    {
        foreach (DomainFileEntity entity in entities)
        {
            if (entity.Domain != AssetHandle<Domain>.None)
                handles.TryAdd(entity.Domain.Id, entity.Domain);

            CollectPlaced(entity.Children, handles);
        }
    }

    private static string FindPlacerName(ImmutableArray<DomainFileEntity> entities, ulong id)
    {
        foreach (DomainFileEntity entity in entities)
        {
            if (entity.Domain.Id == id)
                return entity.Name.Length > 0 ? entity.Name : "an entity";

            string name = FindPlacerName(entity.Children, id);
            if (name.Length > 0)
                return name;
        }

        return string.Empty;
    }

    private static string FindName(Result<ComponentType> type, DomainFileComponent component) =>
        type.Ok ? type.Value.Name : component.Id.ToString(CultureInfo.InvariantCulture);

    // The parts of the domain that it places come first, before the parts under it. A component that no code declares,
    // or whose values do not fit it, logs an error, and the part goes without it.
    private Result<DomainPart> ReadPart(DomainFileEntity entity, AssetFile file, Dictionary<ulong, Domain> placed)
    {
        string name = entity.Name.Length > 0 ? entity.Name : "an entity";
        ImmutableArray<IComponent>.Builder components = ImmutableArray.CreateBuilder<IComponent>();
        foreach (DomainFileComponent component in entity.Components)
        {
            Result<ComponentType> type = types.Find(component.Id);
            Result<object> read = type.Ok ? json.Read(component.Values, type.Value.Type) : Result.Failure(type.Error);
            if (read is { Ok: true, Value: IComponent made })
                components.Add(made);
            else
                log.Error($"{file.Path}'s {name} goes without component {FindName(type, component)}: {read.Error}");
        }

        // Its tags, as one component; an empty name or one past the capacity is left out.
        if (!entity.Tags.IsEmpty)
        {
            Tags tags = default;
            foreach (string tag in entity.Tags.Distinct(StringComparer.Ordinal))
            {
                if (!string.IsNullOrEmpty(tag) && tags.Add(tagNames.Add(tag)))
                    continue;

                log.Warn(
                    $"{file.Path}'s {name} is tagged \"{tag}\", which is left out: a tag needs a name, and an entity "
                        + $"has at most {Tags.Capacity}."
                );
            }

            components.Add(tags);
        }

        ImmutableArray<DomainPart>.Builder children = ImmutableArray.CreateBuilder<DomainPart>();
        if (entity.Domain != AssetHandle<Domain>.None)
        {
            Domain domain = placed[entity.Domain.Id];
            children.AddRange(domain.Parts);
        }

        foreach (DomainFileEntity child in entity.Children)
        {
            Result<DomainPart> part = ReadPart(child, file, placed);
            if (!part.Ok)
                return Result.Failure(part.Error);

            children.Add(part.Value);
        }

        return Result.Success(
            new DomainPart
            {
                Name = entity.Name,
                Components = components.ToImmutable(),
                Placed = entity.Domain,
                Children = children.ToImmutable(),
            }
        );
    }

    // Loads each domain that the entities place, by its id: each one once, however many entities place it, and all of
    // them together.
    private async Task<Result<Dictionary<ulong, Domain>>> LoadPlacedAsync(
        ImmutableArray<DomainFileEntity> entities,
        AssetFile file,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        Dictionary<ulong, AssetHandle<Domain>> handles = [];
        CollectPlaced(entities, handles);
        Dictionary<ulong, Domain> placed = [];
        if (handles.Count == 0)
            return Result.Success(placed);

        Result<Domain>[] loaded = await Task.WhenAll(
                handles.Values.Select(handle => assets.LoadAsync(handle, file.Id, progress, cancel))
            )
            .ConfigureAwait(false);

        // A failure is told by the first entity that places it, as it was when each loaded in turn.
        int at = 0;
        foreach (ulong id in handles.Keys)
        {
            Result<Domain> result = loaded[at++];
            if (!result.Ok)
            {
                return Result.Failure(
                    $"{FindPlacerName(entities, id)} places a domain that does not load: {result.Error}"
                );
            }

            placed.Add(id, result.Value);
        }

        return Result.Success(placed);
    }
}
