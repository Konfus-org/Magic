using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.CommandLine.Commands;

/// <summary>
/// What several commands do the same way: look up an asset by its path, its id or its file's name, read a position typed
/// as x y z, and print an answer.
/// </summary>
internal static class CommandLookups
{
    /// <summary>
    /// Writes <paramref name="answer"/> to <paramref name="file"/>, or to standard output when no file is named.
    /// </summary>
    /// <remarks>
    /// A file gets the JSON indented, for a person to read, and <paramref name="what"/> says in the log what is in it.
    /// </remarks>
    public static void Print(
        ITerminal terminal,
        IFileSystem files,
        JsonDialect json,
        string? file,
        JsonObject answer,
        string what,
        Log log
    )
    {
        string text = answer.ToJsonString(json.Indented);
        if (file is null)
        {
            terminal.WriteResult(text);

            return;
        }

        Result written = files.Write(file, text);
        if (written.Ok)
            log.Info($"{what} {file}.");
        else
            log.Error($"{file} was not written: {written.Error}");
    }

    /// <summary>
    /// Prints <paramref name="asset"/> to standard output, as each command that makes or imports one does.
    /// </summary>
    public static void PrintAsset(ITerminal terminal, JsonDialect json, IndexedFile asset) =>
        terminal.WriteResult(DescribeAsset(asset).ToJsonString(json.Options));

    /// <summary>
    /// The id, the path and the type of <paramref name="asset"/>, as each command that names an asset prints them.
    /// </summary>
    public static JsonObject DescribeAsset(IndexedFile asset) =>
        new()
        {
            ["id"] = asset.Id,
            ["path"] = asset.Path,
            ["type"] = asset.Type,
        };

    /// <summary>
    /// The asset at the path <paramref name="asked"/>, or the one with that id, or else the first whose file has that
    /// name, as every command that names an asset takes one; or why there is none.
    /// </summary>
    public static Result<IndexedFile> FindAsset(Assets assets, string asked)
    {
        if (FindIndexed(assets, asked) is { } indexed)
            return Result.Success(indexed);

        if (ulong.TryParse(asked, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id))
            return Result.Failure($"no asset has the id {id}.");

        return FindNamed(assets, asked).FirstOrDefault() is { } named
            ? Result.Success(named)
            : Result.Failure($"no asset is at {asked}, and no asset's file is named that.");
    }

    /// <summary>
    /// The asset that the first parts of the CLI path <paramref name="path"/> name, and the members of it that the
    /// parts after it name; null when no part of it names an asset.
    /// </summary>
    /// <remarks>
    /// The asset is its path from the name of its project, its gem or Magic, or its id, as <c>query asset</c> names
    /// one. The longest first parts that name an asset win, so that the dots of a path such as
    /// <c>Samples/Materials/Carpet.mat</c> stay with it. At least one member follows the asset: <c>set</c> writes a
    /// value of an asset, never the whole asset.
    /// </remarks>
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

    /// <summary>
    /// The <typeparamref name="T"/> at <paramref name="pathOrName"/>, or else the first whose file has that name.
    /// </summary>
    /// <remarks>
    /// The name is in any case and without its extension (<c>Tree</c> for <c>Prefabs/Tree.prefab</c>). It is none
    /// when there is neither.
    /// </remarks>
    public static AssetHandle<T> FindAsset<T>(Assets assets, string pathOrName)
        where T : IAsset<T>
    {
        AssetHandle<T> atPath = assets.Find<T>(pathOrName);
        if (atPath != AssetHandle<T>.None)
            return atPath;

        foreach (IndexedFile other in FindNamed(assets, pathOrName))
        {
            AssetHandle<T> named = assets.Find<T>(other.Path);
            if (named != AssetHandle<T>.None)
                return named;
        }

        return AssetHandle<T>.None;
    }

    /// <summary>
    /// The three numbers of <paramref name="xyz"/>, each written in <paramref name="style"/>, as a position, or why
    /// they are not one.
    /// </summary>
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

    // The assets whose file is named name, without its extension and in any case, in the order of
    // their paths.
    private static IEnumerable<IndexedFile> FindNamed(Assets assets, string name) =>
        assets
            .Files.Where(other =>
                string.Equals(Path.GetFileNameWithoutExtension(other.Path), name, StringComparison.OrdinalIgnoreCase)
            )
            .OrderBy(other => other.Path, StringComparer.Ordinal);
}
