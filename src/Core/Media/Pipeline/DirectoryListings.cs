using System.Collections.Immutable;
using System.Linq;
using Magic.Debugging;
using Magic.Files;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// The files with a sidecar that each asset directory holds, read once and then kept up to date from the changes that
/// <see cref="Assets.Reload"/> gets, so that a new <see cref="AssetIndex"/> reads no directory again.
/// </summary>
/// <remarks>
/// Any thread.
/// </remarks>
internal sealed class DirectoryListings(IFileSystem files)
{
    private readonly Lock _gate = new();

    private readonly Dictionary<string, ImmutableArray<IndexedFile>> _listings =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// Reads <paramref name="directory"/> and keeps it, replacing what was kept for it.
    /// </summary>
    /// <remarks>
    /// A sidecar without its file is warned about, and a broken one is an error and gives no asset. The sidecars are
    /// read in parallel.
    /// </remarks>
    public void Read(AssetDirectory directory)
    {
        Result<IndexedFile[]> read = ReadUnder(directory, directory.Folder);
        if (!read.Ok)
            Log.Error($"The assets under {directory.Folder} could not be listed: {read.Error}");

        lock (_gate)
        {
            _listings[directory.Folder] = Sort(read.Ok ? read.Value : []);
        }
    }

    /// <summary>
    /// The files of <paramref name="directory"/> as last read, empty for a directory that was not.
    /// </summary>
    public ImmutableArray<IndexedFile> Get(AssetDirectory directory)
    {
        lock (_gate)
        {
            return _listings.TryGetValue(directory.Folder, out ImmutableArray<IndexedFile> found) ? found : [];
        }
    }

    /// <summary>
    /// Reads again only <paramref name="touched"/>, asset paths, in each of
    /// <paramref name="directories"/> that was read: what is gone leaves, and what is there is read.
    /// </summary>
    /// <remarks>
    /// A touched path can be a file, its sidecar (counted as the file) or a folder, which stands for what is under it.
    /// </remarks>
    public void Refresh(ImmutableArray<AssetDirectory> directories, IReadOnlySet<string> touched)
    {
        lock (_gate)
        {
            foreach (AssetDirectory directory in directories)
            {
                if (!_listings.TryGetValue(directory.Folder, out ImmutableArray<IndexedFile> before))
                    continue;

                List<IndexedFile> now = [];
                foreach (IndexedFile file in before)
                {
                    if (!IsUnder(file.Path, touched))
                        now.Add(file);
                }

                foreach (string path in touched)
                {
                    // A path under another root is not in this directory.
                    if (directory.FindFile(path) is not { } full)
                        continue;

                    if (files.FileExists(full + IndexedFile.Sidecar))
                    {
                        if (ReadOne(directory, full + IndexedFile.Sidecar) is { } read)
                            now.Add(read);
                    }
                    else if (files.DirectoryExists(full) && ReadUnder(directory, full) is { Ok: true } read)
                    {
                        now.AddRange(read.Value);
                    }
                }

                _listings[directory.Folder] = Sort(now);
            }
        }
    }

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

    // The assets that the sidecars under folder, in directory, make, read in parallel, or why the folder could not
    // be listed.
    private Result<IndexedFile[]> ReadUnder(AssetDirectory directory, string folder)
    {
        Result<string[]> sidecars = files.EnumerateFiles(folder, "*" + IndexedFile.Sidecar, recursive: true);
        if (!sidecars.Ok)
            return Result.Failure(sidecars.Error);

        IndexedFile?[] read = new IndexedFile?[sidecars.Value.Length];
        Parallel.For(0, read.Length, i => read[i] = ReadOne(directory, sidecars.Value[i]));

        return Result.Success(read.OfType<IndexedFile>().ToArray());
    }

    // The file that sidecar makes an asset, or null, with a log, when it is not one.
    private IndexedFile? ReadOne(AssetDirectory directory, string sidecar)
    {
        string file = sidecar[..^IndexedFile.Sidecar.Length];
        string path = directory.GetPath(file);
        if (!files.FileExists(file))
        {
            Log.Warn($"{path}{IndexedFile.Sidecar} has no {path} beside it.");
            return null;
        }

        Result<IndexedFile> read = AssetIndex.ReadSidecar(files, sidecar, path, file);
        if (!read.Ok)
        {
            Log.Error($"{path}{IndexedFile.Sidecar} is not a sidecar, so {path} is not an asset: {read.Error}");
            return null;
        }

        return read.Value;
    }
}
