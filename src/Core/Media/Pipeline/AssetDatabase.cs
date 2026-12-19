using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// What assets there are, where they are, and what each depends on.
/// </summary>
/// <remarks>
/// It is a value: it is replaced whole under the assets' lock, and any thread can read it.
/// </remarks>
internal sealed record AssetDatabase
{
    public static AssetDatabase Empty { get; } = new();

    /// <summary>
    /// The folders assets are found under, in order, the first winning a path two of them have.
    /// </summary>
    public ImmutableArray<string> Directories { get; init; } = [];

    public AssetIndex Index { get; init; } = AssetIndex.Empty;

    /// <summary>
    /// The generated assets that were named so far (<see cref="Assets.GetGenerated{T, TMade}"/>), by their ids: what
    /// stands for each as its file, and how it is made.
    /// </summary>
    public ImmutableDictionary<ulong, GeneratedAsset> Generated { get; init; } = [];

    /// <summary>
    /// What each asset holds handles to or was made from: an asset is here once that is known, even if it is nothing,
    /// and leaves when its file changes.
    /// </summary>
    private ImmutableDictionary<ulong, ImmutableArray<ulong>> Dependencies { get; init; } = [];

    /// <summary>
    /// What is reached from <paramref name="start"/> through <paramref name="neighbours"/>, however far, each once.
    /// </summary>
    public static HashSet<ulong> Walk(IEnumerable<ulong> start, Func<ulong, IEnumerable<ulong>> neighbours)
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

    /// <summary>
    /// The id to give <paramref name="file"/>, which has no <c>.meta</c> yet: one above the highest id of the asset
    /// directory that holds it, so that the ids of a project, of a gem and of Magic stay apart, and past each id that
    /// another asset directory of the run already holds.
    /// </summary>
    /// <remarks>
    /// Only the files directly in that asset directory count, not the files of an asset directory in it, such as a
    /// gem's folder in a project's folder. In an asset directory with no assets, the ids start at 1. It fails for a
    /// file that no asset directory of the run holds. This is the one rule that gives a new id.
    /// </remarks>
    public Result<ulong> GetNextId(string file)
    {
        if (FindDirectory(file) is not { } directory)
            return Result.Failure($"{file} is in no folder that this run reads assets from.");

        ulong id =
            Index
                .ById.Values.Where(indexed =>
                    ToSlashes(indexed.File).Equals($"{directory}/{indexed.Path}", StringComparison.OrdinalIgnoreCase)
                )
                .Select(indexed => indexed.Id)
                .DefaultIfEmpty()
                .Max() + 1;
        while (Index.ById.ContainsKey(id))
            id++;

        return Result.Success(id);
    }

    /// <summary>
    /// The path that <paramref name="file"/> has as an asset: its path under the asset directory that holds it, as
    /// <c>Materials/Carpet.mat</c>.
    /// </summary>
    /// <remarks>
    /// For a file that no asset directory of the run holds, it is the name of the file.
    /// </remarks>
    public string GetAssetPath(string file) =>
        FindDirectory(file) is { } directory ? ToSlashes(file)[(directory.Length + 1)..] : Path.GetFileName(file);

    /// <summary>
    /// What messages call asset <paramref name="id"/>: its path, or its id when no file has it.
    /// </summary>
    public string GetName(ulong id) => FindFile(id)?.Path ?? $"The asset {id}";

    /// <summary>
    /// The file of asset <paramref name="id"/>, or for a generated asset what stands for it; null when no asset has
    /// the id.
    /// </summary>
    public IndexedFile? FindFile(ulong id)
    {
        if (Index.ById.TryGetValue(id, out IndexedFile? file))
            return file;

        return Generated.TryGetValue(id, out GeneratedAsset? generated) ? generated.File : null;
    }

    /// <summary>
    /// What <paramref name="asset"/> depends on, as far as is known, however deep.
    /// </summary>
    public HashSet<ulong> GetDependencies(ulong asset) => Walk([asset], id => Dependencies.GetValueOrDefault(id, []));

    /// <summary>
    /// This database with <paramref name="dependencies"/> being all <paramref name="asset"/> depends on.
    /// </summary>
    public AssetDatabase SetDependencies(ulong asset, ImmutableArray<ulong> dependencies) =>
        this with
        {
            Dependencies = Dependencies.SetItem(asset, dependencies),
        };

    /// <summary>
    /// This database having forgotten what <paramref name="asset"/> depends on.
    /// </summary>
    public AssetDatabase RemoveDependencies(ulong asset) => this with { Dependencies = Dependencies.Remove(asset) };

    private static string ToSlashes(string path) => path.Replace('\\', '/');

    // The asset directory that holds file, with / between its folders, or null when none does. The longest one wins,
    // because the directory of a gem can be in the directory of a project.
    private string? FindDirectory(string file)
    {
        string asked = ToSlashes(file);

        // The separator is part of the comparison, so that an Assets2 folder does not count as an Assets one.
        return Directories
            .Select(ToSlashes)
            .Where(directory => asked.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase))
            .MaxBy(directory => directory.Length);
    }
}

/// <summary>
/// A generated asset: what stands for its file, with its id, type and path, and how it is made.
/// </summary>
/// <param name="File">
/// Its id, the name of its type, and its path: its source's path, then <c>/</c>, its generator's tag, <c>/</c> and its
/// name. Its file, settings and tags are its source's.
/// </param>
/// <param name="Make">Reads it from the cache, else makes it from its source and caches it.</param>
/// <param name="FindKnownVersion">
/// Its version when it is known without a read of its source, else null.
/// </param>
internal sealed record GeneratedAsset(IndexedFile File, AssetImportRun Make, Func<ulong?> FindKnownVersion);
