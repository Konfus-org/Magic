using System.Collections.Immutable;
using System.Linq;

namespace Magic.Media.Pipeline;

/// <summary>
/// Has a generator with no tag cache what it makes of <paramref name="asset"/>, which is asset <paramref name="id"/> at
/// <paramref name="version"/>, unless the cache has it already.
/// </summary>
/// <remarks>
/// It runs on a worker thread.
/// </remarks>
internal delegate Task AssetGenerateRun(ulong id, ulong version, object asset, CancellationToken cancel);

/// <summary>
/// An asset type, as a <c>.meta</c>'s <c>"type"</c> names it: the type, and how its files are read.
/// </summary>
internal sealed record AssetType(Type Type, AssetImportRun Import);

/// <summary>
/// A part that reads the files of <paramref name="Type"/> that end in one of <paramref name="Extensions"/>.
/// </summary>
internal sealed record AssetFilePart(Type Type, ImmutableArray<string> Extensions, object Part)
{
    /// <summary>
    /// Whether it reads a file of <paramref name="type"/> at <paramref name="path"/>.
    /// </summary>
    /// <remarks>
    /// The extension is matched without case against the end of the path, so <c>.png</c> also matches
    /// <c>.normal.png</c>.
    /// </remarks>
    public bool CanTake(Type type, string path) =>
        Type == type && Extensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether <paramref name="other"/> reads a file that this one reads.
    /// </summary>
    public bool HasClashWith(AssetFilePart other) =>
        Type == other.Type && Extensions.Intersect(other.Extensions, StringComparer.OrdinalIgnoreCase).Any();
}

/// <summary>
/// A generator: its tag, the types that it makes <paramref name="Made"/> assets from, and for one with no tag
/// <paramref name="RunOnEach"/>, which makes its asset of each <paramref name="Source"/> that is imported.
/// </summary>
internal sealed record AssetGenerator(string Tag, Type Source, Type Made, object Generator, AssetGenerateRun RunOnEach)
{
    /// <summary>
    /// Whether <paramref name="other"/> makes the same assets.
    /// </summary>
    public bool HasClashWith(AssetGenerator other) => Tag == other.Tag && Source == other.Source && Made == other.Made;
}

/// <summary>
/// The parts of Core and the gems that read the files of assets, and that generate assets from others.
/// </summary>
/// <remarks>
/// It is a value: it is replaced whole under the assets' lock, and any thread can read it.
/// </remarks>
internal sealed record AssetParts
{
    public static AssetParts Empty { get; } = new();

    /// <summary>
    /// The importers, each for the files of its type that end in its extensions.
    /// </summary>
    public ImmutableArray<AssetFilePart> FileParts { get; init; } = [];

    /// <summary>
    /// The generators, which make assets from the assets of their type.
    /// </summary>
    public ImmutableArray<AssetGenerator> Generators { get; init; } = [];

    /// <summary>
    /// Whether the gems are still being made: a load of a type that no part reads yet waits for them.
    /// </summary>
    public bool IsWaitingForGems { get; init; }

    /// <summary>
    /// The importer that reads the file of a <paramref name="type"/> at <paramref name="path"/>, or null when none
    /// does.
    /// </summary>
    public object? FindImporter(Type type, string path) =>
        FileParts.FirstOrDefault(part => part.CanTake(type, path))?.Part;

    /// <summary>
    /// Why no part reads <paramref name="file"/> as a <paramref name="type"/>: it does not end in an extension that
    /// a part of the type takes, or the type has no part.
    /// </summary>
    public string DescribeMissingPart(Type type, string file)
    {
        string[] extensions = [.. FileParts.Where(part => part.Type == type).SelectMany(part => part.Extensions)];

        return extensions.Length == 0
            ? $"no gem that the project lists reads {type.Name}s."
            : $"a {type.Name}'s file ends in one of {string.Join(", ", extensions)}, not {file}.";
    }
}
