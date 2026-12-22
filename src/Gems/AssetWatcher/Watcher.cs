using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using Magic.Debugging;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.AssetWatcher;

/// <summary>
/// The gem: it watches the folder of each asset directory, and gives what changes to <see cref="Assets.Reload"/> once
/// the files settle.
/// </summary>
/// <remarks>
/// It is for development: a published game lists no such gem, so it holds no watch.
/// </remarks>
public sealed class Watcher : Disposable
{
    // How long the files must stay unchanged before their changes are read. An editor that saves a file, or a build
    // that copies a folder, writes many times in a row.
    private static readonly TimeSpan _settleTime = TimeSpan.FromMilliseconds(300);

    private readonly Assets _assets;

    // Held for the fields below, which the threads of the watches and the worker share.
    private readonly Lock _gate = new();

    private readonly Dictionary<string, FileSystemWatcher> _watches = [with(StringComparer.OrdinalIgnoreCase)];

    // The full paths that the watches saw change and that are not read yet.
    private ImmutableHashSet<string> _touched = ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase);

    // When the watches last saw a change (Stopwatch.GetTimestamp).
    private long _touchedTimestamp;

    // The worker that waits for the files to settle and reads them, until it has read each change.
    private Task _reading = Task.CompletedTask;

    private bool _isEnded;

    internal Watcher(Assets assets)
    {
        _assets = assets;
        Track(EndWatches);
        Track(assets.WatchFolders(Add));
    }

    // Watches folder. Failing to is a warning: a change there is not taken in.
    private void Add(string folder)
    {
        lock (_gate)
        {
            if (_isEnded || _watches.ContainsKey(folder))
                return;

            try
            {
                FileSystemWatcher watch = new(folder, "*.*")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                };
                watch.Created += (_, e) => Touch(e.FullPath);
                watch.Changed += (_, e) => Touch(e.FullPath);
                watch.Deleted += (_, e) => Touch(e.FullPath);
                watch.Renamed += (_, e) =>
                {
                    Touch(e.OldFullPath);
                    Touch(e.FullPath);
                };
                watch.EnableRaisingEvents = true;
                _watches[folder] = watch;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                Log.Warn($"The assets under {folder} are not watched, so a change there is not taken in: {ex.Message}");
            }
        }
    }

    // Records the change that a watch saw at fullPath, and starts the worker.
    private void Touch(string fullPath)
    {
        lock (_gate)
        {
            if (_isEnded)
                return;

            _touched = _touched.Add(fullPath);
            _touchedTimestamp = Stopwatch.GetTimestamp();
            if (!_reading.IsCompleted)
                return;

            _reading = Task.Run(ReadOnceSettledAsync);
            _reading.FireAndForget();
        }
    }

    // Gives the changed paths to the assets once the watches see no change for _settleTime. It reads again while more
    // changes come.
    private async Task ReadOnceSettledAsync()
    {
        while (true)
        {
            ImmutableHashSet<string> touched;
            TimeSpan left;
            lock (_gate)
            {
                if (_isEnded)
                    return;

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

            _assets.Reload(touched);
            lock (_gate)
            {
                if (!_touched.IsEmpty)
                    continue;

                // Done: the next touch sees this and starts a new worker.
                _reading = Task.CompletedTask;

                return;
            }
        }
    }

    private void EndWatches()
    {
        lock (_gate)
        {
            _isEnded = true;
            foreach (FileSystemWatcher watch in _watches.Values)
            {
                watch.Dispose();
            }

            _watches.Clear();
        }
    }
}
