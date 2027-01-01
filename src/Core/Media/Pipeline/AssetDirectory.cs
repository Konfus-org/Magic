using System.Collections.Immutable;
using System.Linq;
using Magic.Debugging;
using Magic.Files;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// A folder that assets are found under, the root that the paths of its assets start with, and the files with a
/// sidecar that it holds.
/// </summary>
/// <remarks>
/// It is a value: <see cref="Read"/> and <see cref="Refresh"/> give a new one, so that a new
/// <see cref="AssetIndex"/> reads no directory again.
/// The root keeps the paths of two asset directories apart: Magic's built-in folder is <c>Magic</c>, a gem's is the
/// gem's name and a project's is the project's name. Its file <c>Shaders/Core/Heap.slang</c> has the asset path
/// <c>Magic/Shaders/Core/Heap.slang</c>.
/// </remarks>
/// <param name="Folder">The folder on disk, with no separator at its end.</param>
/// <param name="Root">The first folder of each asset path in it.</param>
internal sealed record AssetDirectory(string Folder, string Root)
{
    /// <summary>
    /// The files with a sidecar under <see cref="Folder"/> as last read, in the order of their paths.
    /// </summary>
    public ImmutableArray<IndexedFile> Files { get; init; } = [];

    /// <summary>
    /// This directory with its files as <paramref name="files"/> holds them now.
    /// </summary>
    /// <remarks>
    /// A sidecar without its file is warned about, and a broken one is an error and gives no asset. The sidecars are
    /// read in parallel.
    /// </remarks>
    public AssetDirectory Read(IFileSystem files, JsonFormat json, Log log)
    {
        Result<IndexedFile[]> read = ReadUnder(files, json, Folder, log);
        if (!read.Ok)
            log.Error($"The assets under {Folder} were not listed: {read.Error}");

        return this with
        {
            Files = Sort(read.Ok ? read.Value : []),
        };
    }

    /// <summary>
    /// This directory with only <paramref name="touched"/>, asset paths, read again: what is gone leaves, and what is
    /// there is read.
    /// </summary>
    /// <remarks>
    /// A touched path can be a file, its sidecar (counted as the file) or a folder, which stands for what is under it.
    /// </remarks>
    public AssetDirectory Refresh(IFileSystem files, JsonFormat json, IReadOnlySet<string> touched, Log log)
    {
        // Most changes are in one directory: each other one stays as it is, with no sort.
        if (!touched.Any(path => FindFile(path) is not null))
            return this;

        List<IndexedFile> now = [];
        foreach (IndexedFile file in Files)
        {
            if (!IsUnder(file.Path, touched))
                now.Add(file);
        }

        foreach (string path in touched)
        {
            // A path under another root is not in this directory.
            if (FindFile(path) is { } full)
                now.AddRange(ReadAt(files, json, full, log));
        }

        return this with
        {
            Files = Sort(now),
        };
    }

    /// <summary>
    /// The asset path of <paramref name="file"/>, a file or folder under <see cref="Folder"/>: the root, then the path
    /// under the folder, with <c>/</c>.
    /// </summary>
    public string GetPath(string file) => $"{Root}/{file[(Folder.Length + 1)..].Replace('\\', '/')}";

    /// <summary>
    /// The file or folder on disk at asset path <paramref name="path"/>, or null when the path is not under the root.
    /// </summary>
    public string? FindFile(string path)
    {
        if (path.StartsWith(Root + "/", StringComparison.OrdinalIgnoreCase))
            return $"{Folder}/{path[(Root.Length + 1)..]}";

        return path.Equals(Root, StringComparison.OrdinalIgnoreCase) ? Folder : null;
    }

    /// <summary>
    /// Whether <paramref name="file"/> is under <see cref="Folder"/>.
    /// </summary>
    /// <remarks>
    /// The separator is part of the comparison, so that an Assets2 folder does not count as an Assets one.
    /// </remarks>
    public bool HasFile(string file) =>
        file.Replace('\\', '/').StartsWith(Folder.Replace('\\', '/') + "/", StringComparison.OrdinalIgnoreCase);

    // Whether path is one of paths, or under one.
    private static bool IsUnder(string path, IReadOnlySet<string> paths)
    {
        if (paths.Contains(path))
            return true;

        for (
            int slash = path.LastIndexOf('/', StringComparison.Ordinal);
            slash > 0;
            slash = path.LastIndexOf('/', slash - 1, StringComparison.Ordinal)
        )
        {
            if (paths.Contains(path[..slash]))
                return true;
        }

        return false;
    }

    // The order of a directory is its files' paths, so that which of two ids wins does not depend on the listing or on
    // when it was read.
    private static ImmutableArray<IndexedFile> Sort(IEnumerable<IndexedFile> found) =>
        [.. found.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)];

    // The assets at full on disk now: the file there when a sidecar makes it an asset, or those under the folder there.
    private IndexedFile[] ReadAt(IFileSystem files, JsonFormat json, string full, Log log)
    {
        string sidecar = full + IndexedFile.Sidecar;
        if (files.FileExists(sidecar))
            return ReadOne(files, json, sidecar, log) is { } read ? [read] : [];

        return files.DirectoryExists(full) && ReadUnder(files, json, full, log) is { Ok: true } under
            ? under.Value
            : [];
    }

    // The assets that the sidecars under folder make, read in parallel, or why the folder could not be listed.
    private Result<IndexedFile[]> ReadUnder(IFileSystem files, JsonFormat json, string folder, Log log)
    {
        Result<string[]> sidecars = files.EnumerateFiles(folder, "*" + IndexedFile.Sidecar, recursive: true);
        if (!sidecars.Ok)
            return Result.Failure(sidecars.Error);

        IndexedFile?[] read = new IndexedFile?[sidecars.Value.Length];
        Parallel.For(0, read.Length, i => read[i] = ReadOne(files, json, sidecars.Value[i], log));

        return Result.Success(read.OfType<IndexedFile>().ToArray());
    }

    // The file that sidecar makes an asset, or null, with a log, when it is not one.
    private IndexedFile? ReadOne(IFileSystem files, JsonFormat json, string sidecar, Log log)
    {
        string file = sidecar[..^IndexedFile.Sidecar.Length];
        string path = GetPath(file);
        Result<IndexedFile> read = AssetIndex.ReadSidecar(files, json, sidecar, path, file);

        // A component is compiled into its gem, and only its id is read. So a published game has its sidecar alone.
        bool needsFile = read is not { Ok: true, Value.Type: nameof(Component) };
        if (needsFile && !files.FileExists(file))
        {
            log.Warn($"{path}{IndexedFile.Sidecar} has no {path} beside it.");

            return null;
        }

        if (!read.Ok)
        {
            log.Error($"{path}{IndexedFile.Sidecar} is not a sidecar, so {path} is not an asset: {read.Error}");

            return null;
        }

        return read.Value;
    }
}
