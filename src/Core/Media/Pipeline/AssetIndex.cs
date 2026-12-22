using System.Collections.Frozen;
using System.Collections.Immutable;
using System.IO.Hashing;
using System.Text;
using System.Text.Json;
using Magic.Debugging;
using Magic.Files;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// Every file with a <c>.meta</c> sidecar under the asset directories at one moment, by id, path and folder, and the
/// defaults by type.
/// </summary>
/// <remarks>
/// It is a value: indexing again makes a new one, and <see cref="Diff"/> gives what differs between two.
/// </remarks>
internal sealed record AssetIndex
{
    /// <summary>
    /// What a file's sidecar ends in: its name, then this.
    /// </summary>
    public const string Sidecar = ".meta";

    public static AssetIndex Empty { get; } =
        new()
        {
            ById = [],
            ByPath = [],
            ByFolder = [],
            Defaults = [],
        };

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
    /// What <paramref name="directories"/> hold, as <paramref name="listings"/> has them; when two hold the same path, the
    /// first wins.
    /// </summary>
    /// <remarks>
    /// <paramref name="builtIn"/> is the directory whose files are built in. A file with an id that another file has
    /// already is an error and gives no asset, unless it is at the same path in a later directory, which the first
    /// overrides.
    /// </remarks>
    public static AssetIndex Create(
        DirectoryListings listings,
        ImmutableArray<AssetDirectory> directories,
        string builtIn
    )
    {
        Dictionary<ulong, IndexedFile> byId = [];
        Dictionary<string, IndexedFile> byPath = [with(StringComparer.OrdinalIgnoreCase)];
        Dictionary<string, List<string>> byFolder = [with(StringComparer.OrdinalIgnoreCase)];
        Dictionary<string, IndexedFile> defaults = [with(StringComparer.Ordinal)];
        foreach (AssetDirectory directory in directories)
        {
            bool isBuiltIn = string.Equals(directory.Folder, builtIn, StringComparison.OrdinalIgnoreCase);
            foreach (IndexedFile indexed in listings.Get(directory))
            {
                string path = indexed.Path;

                // An id an earlier directory has already: at the same path, that directory's file overrides this one,
                // and is the default when this one is. At another path, it is an error.
                if (byId.TryGetValue(indexed.Id, out IndexedFile? other))
                {
                    if (!string.Equals(other.Path, path, StringComparison.OrdinalIgnoreCase))
                    {
                        Log.Error(
                            $"{path} has the id {indexed.Id}, which {other.Path} has already; it is not an asset until "
                                + "one of them has another."
                        );
                    }
                    else if (isBuiltIn)
                    {
                        AddDefault(defaults, directory, other);
                    }

                    continue;
                }

                byId.Add(indexed.Id, indexed);
                if (isBuiltIn)
                    AddDefault(defaults, directory, indexed);

                // The first directory to have a path wins it, and only that one's file is listed in its folder.
                if (!byPath.TryAdd(path, indexed))
                    continue;

                string folder = GetFolder(path);
                if (!byFolder.TryGetValue(folder, out List<string>? paths))
                {
                    paths = [];
                    byFolder.Add(folder, paths);
                }

                paths.Add(path);
            }
        }

        return new()
        {
            ById = byId.ToFrozenDictionary(),
            ByPath = byPath.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            ByFolder = byFolder.ToFrozenDictionary(
                pair => pair.Key,
                pair => pair.Value.ToImmutableArray(),
                StringComparer.OrdinalIgnoreCase
            ),
            Defaults = defaults.ToFrozenDictionary(StringComparer.Ordinal),
        };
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
    /// The folder <paramref name="path"/> is in: <c>Magic/Materials</c> for <c>Magic/Materials/Default.mat</c>, empty at
    /// the top.
    /// Each place that needs the folder of a path gets it here, so the folders match.
    /// </summary>
    public static string GetFolder(string path)
    {
        int slash = path.LastIndexOf('/', StringComparison.Ordinal);

        return slash < 0 ? string.Empty : path[..slash];
    }

    /// <summary>
    /// The asset the sidecar at <paramref name="sidecar"/> makes <paramref name="file"/>, at <paramref name="path"/>:
    /// its id, its type's name, and the rest of it, the import settings its importer reads.
    /// </summary>
    internal static Result<IndexedFile> ReadSidecar(IFileSystem files, string sidecar, string path, string file)
    {
        Result<byte[]> bytes = files.ReadBytes(sidecar);
        if (!bytes.Ok)
            return Result.Failure(bytes.Error);

        Result<Dictionary<string, JsonElement>> read = Json.Read<Dictionary<string, JsonElement>>(bytes.Value);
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
            Result<object> listed = Json.Read(tagged, typeof(ImmutableArray<string>));
            if (listed is not { Ok: true, Value: ImmutableArray<string> names })
                return Result.Failure($"its \"tags\" are not a list of names: {listed.Error}");

            tags = names;
        }

        Result<JsonElement> settings = Json.Write(read.Value, typeof(Dictionary<string, JsonElement>));

        return settings.Ok
            ? Result.Success(new IndexedFile(value, typeName, path, file, settings.Value) { Tags = tags })
            : Result.Failure(settings.Error);
    }

    // Keeps file, of directory, as the default of its type when its path under the root names it so. The first one
    // found wins: in path order, Materials/Default.mat comes before Materials/Default/Default.mat.
    private static void AddDefault(Dictionary<string, IndexedFile> defaults, AssetDirectory directory, IndexedFile file)
    {
        string name = WithoutExtension(file.Path[(directory.Root.Length + 1)..]);
        string folder = $"{file.Type}s/Default";
        if (
            name.Equals(folder, StringComparison.OrdinalIgnoreCase)
            || name.Equals($"{folder}/Default", StringComparison.OrdinalIgnoreCase)
        )
            defaults.TryAdd(file.Type, file);
    }

    // Materials/Default for Materials/Default.mat.
    private static string WithoutExtension(string path)
    {
        int name = path.LastIndexOf('/', StringComparison.Ordinal) + 1;
        int dot = path.IndexOf('.', name, StringComparison.Ordinal);

        return dot < 0 ? path : path[..dot];
    }
}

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
internal sealed record IndexedFile(ulong Id, string Type, string Path, string File, JsonElement Settings)
{
    /// <summary>
    /// The tags its sidecar gives it, such as <c>"tags": ["terrain"]</c>: each names the generator that makes assets
    /// from it (<see cref="IAssetGenerator{T, TMade}.Tag"/>).
    /// </summary>
    public ImmutableArray<string> Tags { get; init; } = [];
}
