using System.Collections.Immutable;
using System.Linq;

namespace Magic.Media.Pipeline;

// Has a generator with no tag cache what it makes of asset, which is asset id at
// version, unless the cache has it already.
// It runs on a worker thread.
internal delegate Task AssetGenerateRun(ulong id, ulong version, object asset, CancellationToken cancel);

// An asset type, as a .meta's "type" names it: the type, and how its files are read.
internal sealed record AssetType(Type Type, AssetImportRun Import);

// A part that reads the files of Type that end in one of Extensions.
internal sealed record AssetFilePart(Type Type, ImmutableArray<string> Extensions, object Part)
{
    // Whether it reads a file of type at path.
    // The extension is matched without case against the end of the path, so .png also matches
    // .normal.png.
    public bool CanTake(Type type, string path) =>
        Type == type && Extensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    // Whether other reads a file that this one reads.
    public bool HasClashWith(AssetFilePart other) =>
        Type == other.Type && Extensions.Intersect(other.Extensions, StringComparer.OrdinalIgnoreCase).Any();
}

// A generator: its tag, the types that it makes Made assets from, and for one with no tag
// RunOnEach, which makes its asset of each Source that is imported.
internal sealed record AssetGenerator(string Tag, Type Source, Type Made, object Generator, AssetGenerateRun RunOnEach)
{
    // Whether other makes the same assets.
    public bool HasClashWith(AssetGenerator other) => Tag == other.Tag && Source == other.Source && Made == other.Made;
}

// The parts of Core and the gems that read the files of assets, and that generate assets from others.
// It is a value: it is replaced whole under the assets' lock, and any thread can read it.
internal sealed record AssetParts
{
    public static AssetParts Empty { get; } = new();

    // The importers, each for the files of its type that end in its extensions.
    public ImmutableArray<AssetFilePart> FileParts { get; init; } = [];

    // The generators, which make assets from the assets of their type.
    public ImmutableArray<AssetGenerator> Generators { get; init; } = [];

    // Whether the gems are still being made: a load of a type that no part reads yet waits for them.
    public bool IsWaitingForGems { get; init; }

    // The importer that reads the file of a type at path, or null when none
    // does.
    public object? FindImporter(Type type, string path) =>
        FileParts.FirstOrDefault(part => part.CanTake(type, path))?.Part;

    // Why no part reads file as a type: it does not end in an extension that
    // a part of the type takes, or the type has no part.
    public string DescribeMissingPart(Type type, string file)
    {
        string[] extensions = [.. FileParts.Where(part => part.Type == type).SelectMany(part => part.Extensions)];

        return extensions.Length == 0
            ? $"no gem that the project lists reads {type.Name}s."
            : $"a {type.Name}'s file ends in one of {string.Join(", ", extensions)}, not {file}.";
    }
}
