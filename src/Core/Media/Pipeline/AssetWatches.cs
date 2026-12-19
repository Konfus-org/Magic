using System.Collections.Immutable;
using System.Diagnostics;
using Magic.Debugging;
using Magic.Files;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// Watches the asset directories, and reads them again for <paramref name="assets"/> once the changes settle.
/// </summary>
internal sealed class AssetWatches(IFileSystem files, Assets assets) : Disposable
{
    // How long the files must stay unchanged before the watches take in their changes. An editor that saves a file,
    // or a build that copies a folder, writes many times in a row.
    private static readonly TimeSpan _settleTime = TimeSpan.FromMilliseconds(300);

    // Held for the fields below, which the thread of a watch and the worker share.
    private readonly Lock _gate = new();

    // The asset paths that the watches saw change and that are not read yet.
    private ImmutableHashSet<string> _touched = ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase);

    // When the watches last saw a change (Stopwatch.GetTimestamp).
    private long _touchedTimestamp;

    // The worker that waits for the files to settle and reads them, until it has read each change.
    private Task _reading = Task.CompletedTask;

    /// <summary>
    /// Watches <paramref name="directory"/>. Failing to is a warning: a change there is not taken in.
    /// </summary>
    public void Add(AssetDirectory directory)
    {
        Result<IDisposable> watched = files.Watch(directory.Folder, "*.*", fullPath => Touch(directory, fullPath));
        if (!watched.Ok)
        {
            Log.Warn(
                $"The assets under {directory.Folder} are not watched, so a change there is not taken in: {watched.Error}"
            );

            return;
        }

        _ = Track(watched.Value);
    }

    // Reads the asset directories again once the watches see no change for _settleTime, and gives the changed paths
    // to the assets. It reads again while more changes come, or when a directory was added during the read.
    private async Task ReadOnceSettledAsync()
    {
        while (true)
        {
            ImmutableHashSet<string> touched;
            TimeSpan left;
            lock (_gate)
            {
                left = _settleTime - Stopwatch.GetElapsedTime(_touchedTimestamp);
                touched = _touched;
                if (left <= TimeSpan.Zero)
                    _touched = touched.Clear();
            }

            if (left > TimeSpan.Zero)
            {
                await Task.Delay(left).ConfigureAwait(false);
                continue;
            }

            ImmutableArray<AssetDirectory> directories = assets.Database.Directories;
            bool isTaken = assets.Reindex(directories, touched);
            lock (_gate)
            {
                // A directory was added during the read, so read again with it.
                if (!isTaken)
                    _touched = _touched.Union(touched);

                if (!_touched.IsEmpty)
                    continue;

                // Done: the next touch sees this and starts a new worker.
                _reading = Task.CompletedTask;

                return;
            }
        }
    }

    // Records the change that a watch saw at fullPath, in directory, as its asset path, and starts the worker. A change
    // to a sidecar counts as a change to its file.
    private void Touch(AssetDirectory directory, string fullPath)
    {
        if (fullPath.Length <= directory.Folder.Length)
            return;

        string path = directory.GetPath(fullPath);
        if (path.EndsWith(AssetIndex.Sidecar, StringComparison.OrdinalIgnoreCase))
            path = path[..^AssetIndex.Sidecar.Length];

        lock (_gate)
        {
            _touched = _touched.Add(path);
            _touchedTimestamp = Stopwatch.GetTimestamp();
            if (!_reading.IsCompleted)
                return;

            _reading = Task.Run(ReadOnceSettledAsync);
            _reading.FireAndForget();
        }
    }
}
