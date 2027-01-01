using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

// What several commands look up the same way: an asset by its path, its id or its file's name, and a position typed as
// x y z.
internal static class CommandLookups
{
    // The asset at the path asked, or the one with that id, or else the first whose file has that
    // name, as every command that names an asset takes one; or why there is none.
    // With type, only an asset of that type. The name is in any case and without its extension
    // (Tree for Domains/Tree.domain).
    public static Result<IndexedFile> FindAsset(Assets assets, string asked, string? type = null)
    {
        IndexedFile? found =
            FindIndexed(assets, asked) is { } indexed && (type is null || indexed.Type == type)
                ? indexed
                : FindNamed(assets, asked).FirstOrDefault(named => type is null || named.Type == type);

        return found is null
            ? Result.Failure($"no {type ?? "asset"} has the path, the id or the name {asked}.")
            : Result.Success(found);
    }

    // The asset that the first parts of the CLI path path name, and the members of it that the
    // parts after it name; null when no part of it names an asset.
    // The asset is its path from the name of its project, its gem or Magic, or its id, as query asset names
    // one. The longest first parts that name an asset win, so that the dots of a path such as
    // Samples/Materials/Carpet.mat stay with it. At least one member follows the asset: set writes a
    // value of an asset, never the whole asset.
    public static (IndexedFile Asset, string[] Members)? FindAssetPath(Assets assets, string path)
    {
        string[] parts = path.Split('.');
        for (int taken = parts.Length - 1; taken > 0; taken--)
        {
            if (FindIndexed(assets, string.Join('.', parts[..taken])) is { } asset)
                return (asset, parts[taken..]);
        }

        return null;
    }

    // The T at the path asked, or the one with that id, or else the first
    // whose file has that name; or why there is none.
    public static Result<AssetHandle<T>> FindAsset<T>(Assets assets, string asked)
        where T : IAsset<T>
    {
        Result<IndexedFile> found = FindAsset(assets, asked, typeof(T).Name);

        return found.Ok ? Result.Success(new AssetHandle<T>(found.Value.Id)) : Result.Failure(found.Error);
    }

    // The three numbers of xyz, each written in style, as a position, or why
    // they are not one.
    public static Result<Vector3> ParsePosition(ReadOnlySpan<string> xyz, NumberStyles style)
    {
        if (xyz.Length != 3)
            return Result.Failure($"a position is three numbers, x y z, not {xyz.Length}.");

        Span<float> numbers = stackalloc float[3];
        for (int i = 0; i < 3; i++)
        {
            if (!float.TryParse(xyz[i], style, CultureInfo.InvariantCulture, out numbers[i]))
                return Result.Failure($"'{xyz[i]}' is not a number.");
        }

        return Result.Success(new Vector3(numbers));
    }

    // The asset at the path named, or the one with that id; null when there is neither.
    private static IndexedFile? FindIndexed(Assets assets, string named)
    {
        if (assets.FindFile(named) is { } indexed)
            return indexed;

        return ulong.TryParse(named, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id)
            ? assets.FindFile(id)
            : null;
    }

    // The assets whose file is named name, without its extension and in any case, in the order of their paths.
    private static IEnumerable<IndexedFile> FindNamed(Assets assets, string name) =>
        assets
            .Files.Where(other =>
                string.Equals(Path.GetFileNameWithoutExtension(other.Path), name, StringComparison.OrdinalIgnoreCase)
            )
            .OrderBy(other => other.Path, StringComparer.Ordinal);
}
