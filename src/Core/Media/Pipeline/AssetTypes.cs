using System.Collections.Immutable;
using System.Linq;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// Puts what one preprocessor makes of asset <paramref name="id"/> at <paramref name="version"/> in the cache, unless
/// the cache has it already.
/// </summary>
/// <remarks>
/// It runs on a worker thread.
/// </remarks>
internal delegate Task AssetPreprocessRun(ulong id, ulong version, object asset, CancellationToken cancel);

/// <summary>
/// Loads asset <paramref name="id"/> as its type and writes it to <paramref name="file"/>, a path on the machine, or
/// tells why it could not, with each value that holds its default when <paramref name="includesDefaults"/> says so.
/// </summary>
internal delegate Task<Result> AssetExportRun(
    ulong id,
    string file,
    bool includesDefaults,
    IProgress<LoadProgress>? progress,
    CancellationToken cancel
);

/// <summary>
/// An asset type, as a <c>.meta</c>'s <c>"type"</c> names it: the type, and how its files are read and written.
/// </summary>
internal sealed record AssetType(Type Type, AssetImportRun Import, AssetExportRun Export);

/// <summary>
/// A part that reads the files of <paramref name="Type"/> that end in one of <paramref name="Extensions"/>, or writes
/// them when <paramref name="Writes"/> says so.
/// </summary>
internal sealed record AssetPart(Type Type, ImmutableArray<string> Extensions, object Part, bool Writes)
{
    /// <summary>
    /// Whether it reads, or writes, a file of <paramref name="type"/> at <paramref name="path"/>. The extension is
    /// matched without case against the end of the path, so <c>.png</c> also matches <c>.normal.png</c>.
    /// </summary>
    public bool Takes(Type type, string path, bool writes) =>
        Type == type
        && Writes == writes
        && Extensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether <paramref name="other"/> does the same with a file that this one takes.
    /// </summary>
    public bool ClashesWith(AssetPart other) =>
        Type == other.Type
        && Writes == other.Writes
        && Extensions.Intersect(other.Extensions, StringComparer.OrdinalIgnoreCase).Any();
}

/// <summary>
/// What reads, writes and preprocesses the asset types that Magic and the gems hold.
/// </summary>
/// <remarks>
/// It is a value: it is replaced whole under the assets' lock, and any thread can read it.
/// </remarks>
internal sealed record AssetTypes
{
    public static AssetTypes Empty { get; } = new();

    /// <summary>
    /// The importers and the exporters, each for the files of its type that end in its extensions.
    /// </summary>
    public ImmutableArray<AssetPart> Parts { get; init; } = [];

    /// <summary>
    /// What each asset type's load runs after the import, a run for each preprocessor registered for it.
    /// </summary>
    public ImmutableDictionary<Type, ImmutableArray<AssetPreprocessRun>> Preprocessors { get; init; } = [];

    /// <summary>
    /// The generator registered for each tag (<see cref="IAssetGenerator{T, TMade}.Tag"/>), which makes assets from the
    /// assets whose <c>.meta</c> has the tag.
    /// </summary>
    public ImmutableDictionary<string, object> Generators { get; init; } = [];

    /// <summary>
    /// Whether the gems are still being made: a load of a type that no part reads yet waits for them.
    /// </summary>
    public bool IsWaitingForGems { get; init; }

    /// <summary>
    /// The importer that reads the file of a <paramref name="type"/> at <paramref name="path"/>, or null when none
    /// does.
    /// </summary>
    public object? FindImporter(Type type, string path) =>
        Parts.FirstOrDefault(part => part.Takes(type, path, false))?.Part;

    /// <summary>
    /// The exporter that writes a <paramref name="type"/> to the file at <paramref name="path"/>, or null when none
    /// does.
    /// </summary>
    public object? FindExporter(Type type, string path) =>
        Parts.FirstOrDefault(part => part.Takes(type, path, true))?.Part;

    /// <summary>
    /// Why no part reads, or writes, <paramref name="file"/> as a <paramref name="type"/>: it does not end in an
    /// extension that a part of the type takes, or the type has no part.
    /// </summary>
    public string WhyNoPart(Type type, string file, bool writes)
    {
        string[] extensions =
        [
            .. Parts.Where(part => part.Type == type && part.Writes == writes).SelectMany(part => part.Extensions),
        ];

        return extensions.Length == 0
            ? $"no gem the project lists {(writes ? "writes" : "reads")} {type.Name}s."
            : $"a {type.Name}'s file ends in one of {string.Join(", ", extensions)}, not {file}.";
    }
}
