using System.Collections.Immutable;
using System.Linq;
using Magic.Utils;

namespace Magic.Media.Pipeline;

// Where an asset is in being loaded.
internal enum AssetStage : byte
{
    // To be read once the gem expected to read its type registers, or is not started.
    Wanted,

    // Being read on a worker.
    Loading,

    // Made, or failed, and kept.
    Loaded,
}

// Imports asset id as its type, with importer; with none, the import fails.
// A load of the type runs it on a worker thread.
internal delegate Task<Made> AssetImportRun(
    ulong id,
    IndexedFile file,
    object? importer,
    IProgress<LoadProgress>? progress,
    CancellationToken cancel
);

// What a load of an asset gave: the asset or why there is none, its version, and the ids of the handles it holds.
// The version is a hash of the file, its .meta and its importer's version. Only an import that worked gives the
// handles.
internal readonly record struct Made(Result<object> Value, ulong Version, ImmutableArray<ulong> Handles = default);

// What a load of an asset made, held weakly so the GC frees it when nothing else holds it, with its version.
internal sealed record KeptAsset(WeakReference<object> Value, ulong Version);

// One asset asked for, and where it is in being loaded.
internal sealed record AssetEntry
{
    // The type it was first asked for as, the one it loads as.
    public required Type Type { get; init; }

    public required AssetImportRun Import { get; init; }

    public required AssetStage Stage { get; init; }

    // What it made last, of those that worked: what every caller gets, a failed reload included, while something holds
    // it.
    public KeptAsset? Current { get; init; }

    // Why it failed, when nothing it made before is held; kept until its file changes.
    public string Error { get; init; } = string.Empty;

    // The ids of what it is made from: what its importer loaded as it was made last, or has so far as it is made
    // now. When one of them is made again, so is it.
    public ImmutableHashSet<ulong> MadeFrom { get; init; } = [];

    // The ids of the assets that it held a handle to when it was made last. Each side loads on its own.
    public ImmutableHashSet<ulong> Handles { get; init; } = [];

    // The folders its importer listed as it was made last, or has so far as it is made now: when one of them changes,
    // it is made again.
    public ImmutableArray<string> Folders { get; init; } = [];

    // Whether its file changed while it loaded, so it loads again once this load lands.
    public bool IsStale { get; init; }

    // What the first caller watches its first load with.
    public IProgress<LoadProgress>? Progress { get; init; }

    // What the callers that wait for its load to land get; null when none waits.
    public TaskCompletionSource<Made>? Landing { get; init; }

    // What it made last, while something holds it; null when it failed, or what it made was let go.
    public object? GetValue() => Current is { } kept && kept.Value.TryGetTarget(out object? value) ? value : null;

    // What a caller gets once it has loaded: what it made, or why it failed; null when what it made was let go, so it
    // is read again.
    public Made? GetOutcome()
    {
        if (Current is null)
            return new Made(Result.Failure(Error), 0);

        return GetValue() is { } value ? new Made(Result.Success<object>(value), Current.Version) : null;
    }
}

// What has been asked for and made.
// AssetIndex knows which assets there are, and AssetParts what reads them. It is a
// value: it is replaced whole under the assets' lock, and any thread can read it.
internal sealed record AssetLoads
{
    public static AssetLoads Empty { get; } = new();

    public ImmutableDictionary<ulong, AssetEntry> Entries { get; init; } = [];

    // Whether asset id was made from other, however far down.
    public bool IsMadeFrom(ulong id, ulong other) =>
        Walk([id], one => Entries.TryGetValue(one, out AssetEntry? entry) ? entry.MadeFrom : []).Contains(other);

    // What asset id depends on, as far as is known, however far down: what it is made from and
    // what it holds a handle to.
    public HashSet<ulong> GetDependencies(ulong id) =>
        Walk([id], one => Entries.TryGetValue(one, out AssetEntry? entry) ? entry.MadeFrom.Concat(entry.Handles) : []);

    // These loads with asset id made from source, so that a change to the source
    // makes it again; the same loads when it has no entry or already has the source.
    public AssetLoads AddMadeFrom(ulong id, ulong source) =>
        Entries.TryGetValue(id, out AssetEntry? entry)
            ? this with
            {
                Entries = Entries.SetItem(id, entry with { MadeFrom = entry.MadeFrom.Add(source) }),
            }
            : this;

    // These loads with asset id holding a handle to each of handles.
    public AssetLoads AddHandles(ulong id, ImmutableArray<ulong> handles) =>
        Entries.TryGetValue(id, out AssetEntry? entry)
            ? this with
            {
                Entries = Entries.SetItem(id, entry with { Handles = entry.Handles.Union(handles) }),
            }
            : this;

    // What was made from any of changed, however far up.
    public HashSet<ulong> GetMadeFromThese(IEnumerable<ulong> changed)
    {
        ILookup<ulong, ulong> madeInto = Entries
            .SelectMany(pair => pair.Value.MadeFrom, (pair, source) => (Source: source, Id: pair.Key))
            .ToLookup(made => made.Source, made => made.Id);

        return Walk(changed, id => madeInto[id]);
    }

    // The assets whose importers listed a folder one of touched is in.
    public IEnumerable<ulong> GetListers(IReadOnlySet<string> touched)
    {
        HashSet<string> folders = new(touched.Select(AssetIndex.GetFolder), StringComparer.OrdinalIgnoreCase);

        foreach ((ulong id, AssetEntry entry) in Entries)
        {
            if (entry.Folders.Any(folders.Contains))
                yield return id;
        }
    }

    // What is reached from start through neighbors, however far, each one time.
    private static HashSet<ulong> Walk(IEnumerable<ulong> start, Func<ulong, IEnumerable<ulong>> neighbors)
    {
        HashSet<ulong> found = [];
        Stack<ulong> next = new(start);
        while (next.TryPop(out ulong id))
        {
            foreach (ulong neighbor in neighbors(id).Where(found.Add))
            {
                next.Push(neighbor);
            }
        }

        return found;
    }
}
