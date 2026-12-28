using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Magic.Events;
using Magic.Files;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>screenshot</c>: asks the part that draws the frame to save the next frame as a PNG under <c>Screenshots/</c>
/// beside Magic; with <c>--hdr</c>, its lit light before the exposure, as a PFM.
/// </summary>
/// <remarks>
/// The command ends when the renderer wrote the file or gave it up. So the line after it, such as <c>exit</c>, runs
/// when the file is there.
/// While the renderer draws no picture of the window, the command waits, because a later frame can draw one.
/// </remarks>
internal sealed class ScreenshotCommand(EventCoordinator events, ITerminal terminal, Folders folders, TimeProvider time)
{
    // The screenshots that a typed line waits for, by their paths. A command and the game thread both use it.
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _waits = new();

    /// <summary>
    /// Writes the path of each screenshot that the renderer saved as a result, also one that another part asked for,
    /// and ends the wait of the line that asked for it.
    /// </summary>
    /// <remarks>
    /// Game thread.
    /// </remarks>
    public void Update(in Frame frame)
    {
        foreach (ScreenshotSaved saved in frame.Events.Get<ScreenshotSaved>())
        {
            terminal.WriteResult(saved.Path);
            if (_waits.TryRemove(saved.Path, out TaskCompletionSource? wait))
                wait.TrySetResult();
        }

        // The renderer wrote the cause to the log, so the wait only ends.
        foreach (ScreenshotFailed failed in frame.Events.Get<ScreenshotFailed>())
        {
            if (_waits.TryRemove(failed.Path, out TaskCompletionSource? wait))
                wait.TrySetResult();
        }
    }

    /// <summary>
    /// Where the screenshots go.
    /// </summary>
    internal static string GetFolder(Folders folders) => folders.RelativeToInstall("Screenshots");

    /// <summary>
    /// <c>screenshot</c>, which runs <see cref="TakeScreenshotAsync"/>.
    /// </summary>
    internal Command CreateCommand()
    {
        Parameter<bool> hdr = new(
            "--hdr",
            "Save the frame's lit light before the exposure, in linear floats, as a PFM",
            false
        );

        return new Command(
            "screenshot",
            "Saves what the next frame draws as a PNG under Screenshots/ beside Magic",
            (arguments, cancel) => TakeScreenshotAsync(arguments.Get(hdr), cancel)
        )
        {
            Parameters = [hdr],
        };
    }

    private async Task<Result<JsonObject?>> TakeScreenshotAsync(bool hdr, CancellationToken cancel)
    {
        string name = time.GetLocalNow().ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
        string path = IFileSystem.Combine(GetFolder(folders), $"{name}.{(hdr ? "pfm" : "png")}");
        TaskCompletionSource wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _waits[path] = wait;
        events.Publish(new ScreenshotRequested(path));
        try
        {
            await wait.Task.WaitAsync(cancel).ConfigureAwait(false);
        }
        finally
        {
            _waits.TryRemove(path, out _);
        }

        return Command.Done;
    }
}
