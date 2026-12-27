using System.Threading.Channels;
using Magic.Debugging;
using Magic.Files;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.AssetWatcher;

/// <summary>
/// Watches the folder of each asset directory, and gives what changes to <see cref="Assets.Reload"/>
/// once the files settle.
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

    private readonly TimeProvider _time;

    private readonly Log _log;

    // What the threads of the watches saw change and that is not read yet.
    private readonly Channel<Change> _changes = Channel.CreateUnbounded<Change>(
        new UnboundedChannelOptions { SingleReader = true }
    );

    private readonly CancellationTokenSource _stop = new();

    internal Watcher(Assets assets, IFileSystem files, TimeProvider time, Log log)
    {
        _assets = assets;
        _time = time;
        _log = log;
        foreach (string folder in assets.DirectoryFolders)
        {
            Result<Subscription> watch = files.Watch(folder, Touch);
            if (watch.Ok)
                Track(watch.Value);
            else
            {
                log.Warn(
                    $"The assets under {folder} are not watched, so a change there is not taken in: {watch.Error}"
                );
            }
        }

        ReadOnceSettledAsync(_stop.Token).FireAndForget(_log);
    }

    protected override void OnDispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    private void Touch(string fullPath) => _changes.Writer.TryWrite(new Change(fullPath, _time.GetTimestamp()));

    // Gives the changed paths to the assets once the watches see no change for _settleTime, again and again until the
    // watcher ends.
    private async Task ReadOnceSettledAsync(CancellationToken cancel)
    {
        while (await _changes.Reader.WaitToReadAsync(cancel).ConfigureAwait(false))
        {
            HashSet<string> touched = [with(StringComparer.OrdinalIgnoreCase)];
            TimeSpan left;
            do
            {
                left = TimeSpan.Zero;
                while (_changes.Reader.TryRead(out Change change))
                {
                    touched.Add(change.FullPath);
                    left = _settleTime - _time.GetElapsedTime(change.Timestamp);
                }

                if (left > TimeSpan.Zero)
                    await Task.Delay(left, _time, cancel).ConfigureAwait(false);
            } while (left > TimeSpan.Zero);

            // A task of its own, so that a reload that throws is logged and the next changes are still read.
            Task reload = Task.Run(() => _assets.Reload(touched), cancel);
            reload.FireAndForget(_log);
            await reload.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // A full path that a watch saw change, and when (TimeProvider.GetTimestamp).
    private readonly record struct Change(string FullPath, long Timestamp);
}
