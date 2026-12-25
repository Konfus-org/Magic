using System.Collections.Frozen;
using System.Collections.Immutable;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Text;
using System.Text.Json;
using Magic.Debugging;
using Magic.Files;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// What assets there are at one moment, and where they are: the asset directories, every file with a <c>.meta</c>
/// sidecar under them by id, path and folder, the defaults by type, and the generated assets.
/// </summary>
/// <remarks>
/// It is a value: indexing again makes a new one, and <see cref="Diff"/> gives what differs between two. It is
/// replaced whole under the assets' lock, and any thread can read it.
/// </remarks>
internal sealed record AssetIndex
{
    public static AssetIndex Empty { get; } =
        new()
        {
            Directories = [],
            ById = [],
            ByPath = [],
            ByFolder = [],
            Defaults = [],
        };

    /// <summary>
    /// The folders assets are found under, with their roots and files, in order, the first winning a path two of them
    /// have.
    /// </summary>
    public required ImmutableArray<AssetDirectory> Directories { get; init; }

    public required FrozenDictionary<ulong, IndexedFile> ById { get; init; }

    /// <summary>
    /// Each path's file, from the first asset directory that has one there.
    /// </summary>
    public required FrozenDictionary<string, IndexedFile> ByPath { get; init; }

    /// <summary>
    /// The paths directly in each folder, an asset directory's own being its root, as <c>Magic</c>.
    /// </summary>
    public required FrozenDictionary<string, ImmutableArray<string>> ByFolder { get; init; }

    /// <summary>
    /// The default asset of each type, by the type's name: the built-in asset named Default in the folder named for the
    /// type, as <c>Magic/Materials/Default.mat</c>, or in its own folder, as
    /// <c>Magic/Domains/Default/Default.domain</c>.
    /// </summary>
    public required FrozenDictionary<string, IndexedFile> Defaults { get; init; }

    /// <summary>
    /// The generated assets that were named so far
    /// (<see cref="Assets.GetGenerated{T, TMade}(AssetHandle{T}, string, string)"/>), by their ids: what stands for
    /// each as its file, and how it is made.
    /// </summary>
    public ImmutableDictionary<ulong, GeneratedAsset> Generated { get; init; } = [];

    /// <summary>
    /// What <paramref name="directories"/> hold, as each was last read; when two hold the same path, the first wins.
    /// </summary>
    /// <remarks>
    /// <paramref name="builtIn"/> is the directory whose files are built in. A file with an id that another file has
    /// already is an error and gives no asset, unless it is at the same path in a later directory, which the first
    /// overrides.
    /// </remarks>
    public static AssetIndex Create(ImmutableArray<AssetDirectory> directories, string builtIn, Log log)
    {
        Dictionary<ulong, IndexedFile> byId = [];
        Dictionary<string, IndexedFile> byPath = [with(StringComparer.OrdinalIgnoreCase)];
        Dictionary<string, List<string>> byFolder = [with(StringComparer.OrdinalIgnoreCase)];
        Dictionary<string, IndexedFile> defaults = [with(StringComparer.Ordinal)];
        foreach (AssetDirectory directory in directories)
        {
            bool isBuiltIn = string.Equals(directory.Folder, builtIn, StringComparison.OrdinalIgnoreCase);
            foreach (IndexedFile indexed in directory.Files)
            {
                AddFile(directory, isBuiltIn, indexed);
            }
        }

        return new()
        {
            Directories = directories,
            ById = byId.ToFrozenDictionary(),
            ByPath = byPath.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            ByFolder = byFolder.ToFrozenDictionary(
                pair => pair.Key,
                pair => pair.Value.ToImmutableArray(),
                StringComparer.OrdinalIgnoreCase
            ),
            Defaults = defaults.ToFrozenDictionary(StringComparer.Ordinal),
        };

        void AddFile(AssetDirectory directory, bool isBuiltIn, IndexedFile indexed)
        {
            string path = indexed.Path;

            // An id an earlier directory has already: at the same path, that directory's file overrides this one, and
            // is the default when this one is. At another path, it is an error.
            if (byId.TryGetValue(indexed.Id, out IndexedFile? other))
            {
                if (!string.Equals(other.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    log.Error(
                        $"{path} has the id {indexed.Id}, which {other.Path} has already; it is not an asset until "
                            + "one of them has another."
                    );
                }
                else if (isBuiltIn)
                    AddDefault(defaults, directory, other);

                return;
            }

            byId.Add(indexed.Id, indexed);
            if (isBuiltIn)
                AddDefault(defaults, directory, indexed);

            // The first directory to have a path wins it, and only that one's file is listed in its folder.
            if (!byPath.TryAdd(path, indexed))
                return;

            string folder = GetFolder(path);
            if (!byFolder.TryGetValue(folder, out List<string>? paths))
            {
                paths = [];
                byFolder.Add(folder, paths);
            }

            paths.Add(path);
        }
    }

    /// <summary>
    /// The assets to make again after the index went from <paramref name="before"/> to <paramref name="now"/> and the
    /// files at <paramref name="touched"/> changed.
    /// </summary>
    /// <remarks>
    /// These are the assets whose file is gone, is another file now, or was touched. <paramref name="touched"/> holds
    /// asset paths, and a <c>.meta</c> counts as its file.
    /// </remarks>
    public static HashSet<ulong> Diff(AssetIndex before, AssetIndex now, IReadOnlySet<string> touched)
    {
        HashSet<ulong> changed = [];
        foreach (IndexedFile old in before.ById.Values)
        {
            if (!now.ById.ContainsKey(old.Id))
                changed.Add(old.Id);
        }

        foreach (IndexedFile file in now.ById.Values)
        {
            before.ById.TryGetValue(file.Id, out IndexedFile? old);
            if (!string.Equals(old?.File, file.File, StringComparison.Ordinal) || touched.Contains(file.Path))
                changed.Add(file.Id);
        }

        return changed;
    }

    /// <summary>
    /// A hash of a file's <paramref name="bytes"/>, its sidecar's <paramref name="settings"/> and the
    /// <paramref name="importerVersion"/> of what reads it, which changes when any does: the version of the asset they
    /// make.
    /// </summary>
    public static ulong ComputeVersion(ReadOnlySpan<byte> bytes, JsonElement settings, int importerVersion)
    {
        XxHash3 hash = new();
        hash.Append(bytes);
        hash.Append(Encoding.UTF8.GetBytes(settings.GetRawText()));
        hash.Append(BitConverter.GetBytes(importerVersion));

        return hash.GetCurrentHashAsUInt64();
    }

    /// <summary>
    /// The folder <paramref name="path"/> is in: <c>Magic/Materials</c> for <c>Magic/Materials/Default.mat</c>, empty
    /// at the top.
    /// </summary>
    /// <remarks>
    /// Each place that needs the folder of a path gets it here, so the folders match.
    /// </remarks>
    public static string GetFolder(string path)
    {
        int slash = path.LastIndexOf('/', StringComparison.Ordinal);

        return slash < 0 ? string.Empty : path[..slash];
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
    public Result<ulong> FindNextId(string file)
    {
        if (FindDirectory(file) is not { } directory)
            return Result.Failure($"{file} is in no folder that this run reads assets from.");

        ulong id =
            ById.Values.Where(indexed =>
                    directory.FindFile(indexed.Path) is { } held
                    && ToSlashes(indexed.File).Equals(ToSlashes(held), StringComparison.OrdinalIgnoreCase)
                )
                .Select(indexed => indexed.Id)
                .DefaultIfEmpty()
                .Max() + 1;
        while (ById.ContainsKey(id))
        {
            id++;
        }

        return Result.Success(id);
    }

    /// <summary>
    /// The path that <paramref name="file"/> has as an asset: the root of the asset directory that holds it, then its
    /// path in that directory, as <c>Samples/Materials/Carpet.mat</c>.
    /// </summary>
    /// <remarks>
    /// For a file that no asset directory of the run holds, it is the name of the file.
    /// </remarks>
    public string GetAssetPath(string file) =>
        FindDirectory(file) is { } directory ? directory.GetPath(file) : Path.GetFileName(file);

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
        if (ById.TryGetValue(id, out IndexedFile? file))
            return file;

        return Generated.TryGetValue(id, out GeneratedAsset? generated) ? generated.File : null;
    }

    /// <summary>
    /// The asset the sidecar at <paramref name="sidecar"/> makes <paramref name="file"/>, at <paramref name="path"/>:
    /// its id, its type's name, and the rest of it, the import settings its importer reads.
    /// </summary>
    internal static Result<IndexedFile> ReadSidecar(
        IFileSystem files,
        JsonDialect json,
        string sidecar,
        string path,
        string file
    )
    {
        Result<byte[]> bytes = files.ReadBytes(sidecar);
        if (!bytes.Ok)
            return Result.Failure(bytes.Error);

        Result<Dictionary<string, JsonElement>> read = json.Read<Dictionary<string, JsonElement>>(bytes.Value);
        if (!read.Ok)
            return Result.Failure(read.Error);

        if (
            !read.Value.Remove("id", out JsonElement id)
            || id.ValueKind != JsonValueKind.Number
            || !id.TryGetUInt64(out ulong value)
            || value == 0
        )
        {
            return Result.Failure("it needs an \"id\", a whole number above 0.");
        }

        if (
            !read.Value.Remove("type", out JsonElement type)
            || type.ValueKind != JsonValueKind.String
            || type.GetString() is not { Length: > 0 } typeName
        )
        {
            return Result.Failure("it needs a \"type\", the name of the asset type it is, such as \"Material\".");
        }

        ImmutableArray<string> tags = [];
        if (read.Value.Remove("tags", out JsonElement tagged))
        {
            Result<object> listed = json.Read(tagged, typeof(ImmutableArray<string>));
            if (listed is not { Ok: true, Value: ImmutableArray<string> names })
                return Result.Failure($"its \"tags\" are not a list of names: {listed.Error}");

            tags = names;
        }

        Result<JsonElement> settings = json.Write(read.Value, typeof(Dictionary<string, JsonElement>));

        return settings.Ok
            ? Result.Success(new IndexedFile(value, typeName, path, file, settings.Value) { Tags = tags })
            : Result.Failure(settings.Error);
    }

    // The asset directory that holds file, or null when none does. The longest one wins, because the directory of a
    // gem can be in the directory of a project.
    internal AssetDirectory? FindDirectory(string file) =>
        Directories.Where(directory => directory.Holds(file)).MaxBy(directory => directory.Folder.Length);

    // Keeps file, of directory, as the default of its type when its path under the root names it so. The first one
    // found wins: in path order, Materials/Default.mat comes before Materials/Default/Default.mat.
    private static void AddDefault(Dictionary<string, IndexedFile> defaults, AssetDirectory directory, IndexedFile file)
    {
        string name = RemoveExtension(file.Path[(directory.Root.Length + 1)..]);
        string folder = $"{file.Type}s/Default";
        if (
            name.Equals(folder, StringComparison.OrdinalIgnoreCase)
            || name.Equals($"{folder}/Default", StringComparison.OrdinalIgnoreCase)
        )
        {
            defaults.TryAdd(file.Type, file);
        }
    }

    private static string ToSlashes(string path) => path.Replace('\\', '/');

    // Materials/Default for Materials/Default.mat.
    private static string RemoveExtension(string path)
    {
        int name = path.LastIndexOf('/', StringComparison.Ordinal) + 1;
        int dot = path.IndexOf('.', name, StringComparison.Ordinal);

        return dot < 0 ? path : path[..dot];
    }
}

/// <summary>
/// A generated asset: what stands for its file, with its id, type and path, and how it is made.
/// </summary>
/// <param name="File">
/// Its id, the name of its type, and its path: its source's path, then <c>/</c>, its generator's tag when it has one,
/// <c>/</c> and its name. Its file, settings and tags are its source's.
/// </param>
/// <param name="Create">Reads it from the cache, else makes it from its source and caches it.</param>
/// <param name="FindKnownVersion">
/// Its version when it is known without a read of its source, else null.
/// </param>
internal sealed record GeneratedAsset(IndexedFile File, AssetImportRun Create, Func<ulong?> FindKnownVersion);

/// <summary>
/// A file with a sidecar under an asset directory.
/// </summary>
/// <param name="Id">The id its sidecar holds.</param>
/// <param name="Type">The name of the asset type its sidecar says it is, such as <c>Material</c>.</param>
/// <param name="Path">
/// Its asset path: its asset directory's root, then where it is in that directory, with <c>/</c>
/// (<see cref="AssetDirectory"/>).
/// </param>
/// <param name="File">Where it is on disk.</param>
/// <param name="Settings">Its sidecar without the id, the type and the tags: its importer's import settings.</param>
public sealed record IndexedFile(ulong Id, string Type, string Path, string File, JsonElement Settings)
{
    /// <summary>
    /// What a file's sidecar ends in: its name, then this.
    /// </summary>
    public const string Sidecar = ".meta";

    /// <summary>
    /// The tags its sidecar gives it, such as <c>"tags": ["terrain"]</c>: each names the generator that makes assets
    /// from it (<see cref="IAssetGenerator{T, TMade}.Tag"/>).
    /// </summary>
    public ImmutableArray<string> Tags { get; init; } = [];
}
