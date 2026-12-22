using System.Collections.Immutable;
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
/// An asset type, as a <c>.meta</c>'s <c>"type"</c> names it: the type, and how its files are read and written. Core
/// reads and writes the files itself in <paramref name="Format"/>, and a gem does when it is null.
/// </summary>
internal sealed record AssetType(Type Type, AssetFileFormat? Format, AssetImportRun Import, AssetExportRun Export);

/// <summary>
/// The asset types that Magic and the gems hold, and what reads, writes and preprocesses each.
/// </summary>
/// <remarks>
/// It is a value: it is replaced whole under the assets' lock, and any thread can read it.
/// </remarks>
internal sealed record AssetTypes
{
    public static AssetTypes Empty { get; } = new();

    /// <summary>
    /// Every asset type Magic and the gems hold, by the name a <c>.meta</c> gives it.
    /// </summary>
    public ImmutableDictionary<string, AssetType> ByName { get; init; } = [];

    /// <summary>
    /// The gem that reads each asset type.
    /// </summary>
    public ImmutableDictionary<Type, object> Importers { get; init; } = [];

    /// <summary>
    /// The gem that writes each asset type.
    /// </summary>
    public ImmutableDictionary<Type, object> Exporters { get; init; } = [];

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
    /// The asset types each gem not made yet will read, by the gem's name: a load of one waits for it.
    /// </summary>
    public ImmutableDictionary<string, ImmutableArray<Type>> Expected { get; init; } = [];

    /// <summary>
    /// The format in which Core reads and writes <paramref name="type"/>'s files itself, or null when a gem does.
    /// </summary>
    public AssetFileFormat? FindFormat(Type type) =>
        ByName.GetValueOrDefault(type.Name) is { } held && held.Type == type ? held.Format : null;
}
