using System.Collections.Immutable;
using System.Linq;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// Where an asset is in being loaded.
/// </summary>
internal enum AssetStage : byte
{
    /// <summary>
    /// To be read once the gem expected to read its type registers, or is not made.
    /// </summary>
    Wanted,

    /// <summary>
    /// Being read on a worker.
    /// </summary>
    Loading,

    /// <summary>
    /// Made, or failed, and kept.
    /// </summary>
    Loaded,
}

/// <summary>
/// Imports asset <paramref name="id"/> as its type, with <paramref name="importer"/>; with none, the import fails.
/// </summary>
/// <remarks>
/// A load of the type runs it on a worker thread.
/// </remarks>
internal delegate Task<Made> AssetImportRun(
    ulong id,
    IndexedFile file,
    object? importer,
    IProgress<LoadProgress>? progress,
    CancellationToken cancel
);

/// <summary>
/// What a load of an asset gave: the asset or why there is none, its version, and the ids of the handles it holds.
/// </summary>
/// <remarks>
/// The version is a hash of the file, its <c>.meta</c> and its importer's version. Only an import that worked gives the
/// handles.
/// </remarks>
internal readonly record struct Made(Result<object> Value, ulong Version, ImmutableArray<ulong> Handles = default);

/// <summary>
/// One asset that another depends on.
/// </summary>
/// <param name="Id">The id of the asset that is depended on.</param>
/// <param name="IsMadeFrom">
/// True when the importer of the other loaded it, so the other is made again when it is. False when the other only
/// holds a handle to it: each side then loads on its own.
/// </param>
internal readonly record struct AssetDependency(ulong Id, bool IsMadeFrom);

/// <summary>
/// What a load of an asset made, held weakly so the GC frees it when nothing else holds it, with its version.
/// </summary>
internal sealed record KeptAsset(WeakReference<object> Value, ulong Version);

/// <summary>
/// One asset asked for, and where it is in being loaded.
/// </summary>
internal sealed record AssetEntry
{
    /// <summary>
    /// The type it was first asked for as, the one it loads as.
    /// </summary>
    public required Type Type { get; init; }

    public required AssetImportRun Import { get; init; }

    public required AssetStage Stage { get; init; }

    /// <summary>
    /// What it made last, of those that worked: what every caller gets, a failed reload included, while something holds
    /// it.
    /// </summary>
    public KeptAsset? Current { get; init; }

    /// <summary>
    /// Why it failed, when nothing it made before is held; kept until its file changes.
    /// </summary>
    public string Error { get; init; } = string.Empty;

    /// <summary>
    /// What it depends on, each one time: what its importer loaded as it was made last, or has so far as it is made
    /// now, and the handles that it held when it was made last.
    /// </summary>
    public ImmutableArray<AssetDependency> DependsOn { get; init; } = [];

    /// <summary>
    /// The folders its importer listed as it was made last, or has so far as it is made now: when one of them changes,
    /// it is made again.
    /// </summary>
    public ImmutableArray<string> Folders { get; init; } = [];

    /// <summary>
    /// Whether its file changed while it loaded, so it loads again once this load lands.
    /// </summary>
    public bool IsStale { get; init; }

    /// <summary>
    /// What the first caller watches its first load with.
    /// </summary>
    public IProgress<LoadProgress>? Progress { get; init; }

    /// <summary>
    /// What the callers that wait for its load to land get; null when none waits.
    /// </summary>
    public TaskCompletionSource<Made>? Landing { get; init; }

    /// <summary>
    /// The ids of what it is made from: when one of them is made again, so is it.
    /// </summary>
    public IEnumerable<ulong> MadeFrom =>
        DependsOn.Where(static each => each.IsMadeFrom).Select(static each => each.Id);

    /// <summary>
    /// What it made last, while something holds it; null when it failed, or what it made was let go.
    /// </summary>
    public object? GetValue() => Current is { } kept && kept.Value.TryGetTarget(out object? value) ? value : null;

    /// <summary>
    /// What a caller gets once it has loaded: what it made, or why it failed; null when what it made was let go, so it
    /// is read again.
    /// </summary>
    public Made? GetOutcome()
    {
        if (Current is null)
            return new Made(Result.Failure(Error), 0);

        return GetValue() is { } value ? new Made(Result.Success<object>(value), Current.Version) : null;
    }
}

/// <summary>
/// What has been asked for and made.
/// </summary>
/// <remarks>
/// <see cref="AssetIndex"/> knows which assets there are, and <see cref="AssetTypes"/> what reads them. It is a
/// value: it is replaced whole under the assets' lock, and any thread can read it.
/// </remarks>
internal sealed record AssetLoads
{
    public static AssetLoads Empty { get; } = new();

    public ImmutableDictionary<ulong, AssetEntry> Entries { get; init; } = [];

    /// <summary>
    /// Whether asset <paramref name="id"/> was made from <paramref name="other"/>, however far down.
    /// </summary>
    public bool IsMadeFrom(ulong id, ulong other) =>
        Walk([id], one => Entries.TryGetValue(one, out AssetEntry? entry) ? entry.MadeFrom : []).Contains(other);

    /// <summary>
    /// What asset <paramref name="id"/> depends on, as far as is known, however far down: what it is made from and
    /// what it holds a handle to.
    /// </summary>
    public HashSet<ulong> GetDependencies(ulong id) =>
        Walk(
            [id],
            one => Entries.TryGetValue(one, out AssetEntry? entry) ? entry.DependsOn.Select(static each => each.Id) : []
        );

    /// <summary>
    /// These loads with asset <paramref name="id"/> made from <paramref name="source"/>, so that a change to the source
    /// makes it again; the same loads when it has no entry or already has the source.
    /// </summary>
    public AssetLoads AddMadeFrom(ulong id, ulong source) => Add(id, new AssetDependency(source, true));

    /// <summary>
    /// These loads with asset <paramref name="id"/> holding a handle to each of <paramref name="handles"/>. One that
    /// it is made from stays so.
    /// </summary>
    public AssetLoads AddHandles(ulong id, ImmutableArray<ulong> handles)
    {
        AssetLoads loads = this;
        foreach (ulong handle in handles)
        {
            loads = loads.Add(id, new AssetDependency(handle, false));
        }

        return loads;
    }

    /// <summary>
    /// What was made from any of <paramref name="changed"/>, however far up.
    /// </summary>
    public HashSet<ulong> GetMadeFromThese(IEnumerable<ulong> changed)
    {
        ILookup<ulong, ulong> madeInto = Entries
            .SelectMany(pair => pair.Value.MadeFrom, (pair, source) => (Source: source, Id: pair.Key))
            .ToLookup(made => made.Source, made => made.Id);

        return Walk(changed, id => madeInto[id]);
    }

    /// <summary>
    /// The assets whose importers listed a folder one of <paramref name="touched"/> is in.
    /// </summary>
    public IEnumerable<ulong> GetListersOf(IReadOnlySet<string> touched)
    {
        HashSet<string> folders = new(touched.Select(AssetIndex.GetFolder), StringComparer.OrdinalIgnoreCase);

        foreach ((ulong id, AssetEntry entry) in Entries)
        {
            foreach (string folder in entry.Folders)
            {
                if (folders.Contains(folder))
                {
                    yield return id;
                    break;
                }
            }
        }
    }

    // What is reached from start through neighbours, however far, each one time.
    private static HashSet<ulong> Walk(IEnumerable<ulong> start, Func<ulong, IEnumerable<ulong>> neighbours)
    {
        HashSet<ulong> found = [];
        Stack<ulong> next = new(start);
        while (next.TryPop(out ulong id))
        {
            foreach (ulong neighbour in neighbours(id))
            {
                if (found.Add(neighbour))
                    next.Push(neighbour);
            }
        }

        return found;
    }

    // These loads with asset id depending on added; the same loads when it has no entry, or depends on it already. A
    // "made from" takes the place of a handle to the same asset, and never the other way.
    private AssetLoads Add(ulong id, AssetDependency added)
    {
        if (!Entries.TryGetValue(id, out AssetEntry? entry))
            return this;

        AssetDependency handle = added with { IsMadeFrom = false };
        if (entry.DependsOn.Contains(added) || entry.DependsOn.Contains(added with { IsMadeFrom = true }))
            return this;

        return this with
        {
            Entries = Entries.SetItem(id, entry with { DependsOn = entry.DependsOn.Remove(handle).Add(added) }),
        };
    }
}
