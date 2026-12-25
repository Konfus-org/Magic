using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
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
internal sealed class Watcher : Disposable
{
    // How long the files must stay unchanged before their changes are read. An editor that saves a file, or a build
    // that copies a folder, writes many times in a row.
    private static readonly TimeSpan _settleTime = TimeSpan.FromMilliseconds(300);

    private readonly Assets _assets;

    private readonly Log _log;

    // Only the constructor and the end of the watcher use it.
    private readonly List<FileSystemWatcher> _watches = [];

    // What the threads of the watches saw change and that is not read yet.
    private readonly Channel<Change> _changes = Channel.CreateUnbounded<Change>(
        new UnboundedChannelOptions { SingleReader = true }
    );

    private readonly CancellationTokenSource _ending = new();

    internal Watcher(Assets assets, Log log)
    {
        _assets = assets;
        _log = log;
        foreach (string folder in assets.DirectoryFolders)
        {
            Watch(folder);
        }

        ReadOnceSettledAsync(_ending.Token).FireAndForget(_log);
    }

    protected override void OnDispose()
    {
        _ending.Cancel();
        _ending.Dispose();
        foreach (FileSystemWatcher watch in _watches)
        {
            watch.Dispose();
        }
    }

    // Watches folder, from the constructor. Failing to is a warning: a change there is not taken in.
    private void Watch(string folder)
    {
        try
        {
            FileSystemWatcher watch = new(folder, "*.*")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
            };
            _watches.Add(watch);
            watch.Created += (_, change) => Touch(change.FullPath);
            watch.Changed += (_, change) => Touch(change.FullPath);
            watch.Deleted += (_, change) => Touch(change.FullPath);
            watch.Renamed += (_, change) =>
            {
                Touch(change.OldFullPath);
                Touch(change.FullPath);
            };
            watch.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _log.Warn($"The assets under {folder} are not watched, so a change there is not taken in: {ex.Message}");
        }
    }

    private void Touch(string fullPath) => _changes.Writer.TryWrite(new Change(fullPath, Stopwatch.GetTimestamp()));

    // Gives the changed paths to the assets once the watches see no change for _settleTime, again and again until the
    // watcher ends.
    private async Task ReadOnceSettledAsync(CancellationToken ending)
    {
        while (await _changes.Reader.WaitToReadAsync(ending).ConfigureAwait(false))
        {
            HashSet<string> touched = [with(StringComparer.OrdinalIgnoreCase)];
            TimeSpan left;
            do
            {
                left = TimeSpan.Zero;
                while (_changes.Reader.TryRead(out Change change))
                {
                    touched.Add(change.FullPath);
                    left = _settleTime - Stopwatch.GetElapsedTime(change.Timestamp);
                }

                if (left > TimeSpan.Zero)
                    await Task.Delay(left, ending).ConfigureAwait(false);
            } while (left > TimeSpan.Zero);

            // A task of its own, so that a reload that throws is logged and the next changes are still read.
            Task reload = Task.Run(() => _assets.Reload(touched), ending);
            reload.FireAndForget(_log);
            await reload.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // A full path that a watch saw change, and when (Stopwatch.GetTimestamp).
    private readonly record struct Change(string FullPath, long Timestamp);
}
