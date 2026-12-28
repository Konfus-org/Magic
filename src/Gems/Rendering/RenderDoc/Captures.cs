using System.Globalization;
using System.Text.Json.Nodes;
using Magic.CLI;
using Magic.Debugging;
using Magic.Files;
using Magic.Utils;

namespace Magic.RenderDoc;

/// <summary>
/// The captures of the RenderDoc that started Magic: it asks RenderDoc for the next frames into <c>Captures/</c> beside
/// Magic, and logs the path of each capture file that RenderDoc writes.
/// </summary>
/// <remarks>
/// RenderDoc starts and ends a capture at the presents of the window, so a run with no window captures nothing. Game
/// thread.
/// </remarks>
internal sealed class Captures
{
    // Null when RenderDoc did not start Magic.
    private readonly RenderDocApi? _api;

    private readonly bool _hasWindow;

    private readonly Folders _folders;

    private readonly TimeProvider _time;

    private readonly Log _log;

    // The capture files that the log names already.
    private int _logged;

    internal Captures(RenderDocApi? api, bool hasWindow, Folders folders, TimeProvider time, Log log)
    {
        _api = api;
        _hasWindow = hasWindow;
        _folders = folders;
        _time = time;
        _log = log;
    }

    /// <summary>
    /// Logs the path of each capture file that RenderDoc wrote since the last call.
    /// </summary>
    /// <remarks>
    /// A file is written a few frames after it was asked for, so this runs each frame.
    /// </remarks>
    public void LogWritten()
    {
        if (_api is null)
            return;

        for (int count = _api.CaptureCount; _logged < count; _logged++)
        {
            Result<string> captured = _api.TryGetCapture(_logged);
            if (captured.Ok)
                _log.Info($"RenderDoc wrote the capture {captured.Value}");
            else
                _log.Error($"The capture was not written: {captured.Error}");
        }
    }

    /// <summary>
    /// <c>render-doc</c>, which runs <see cref="Capture"/>.
    /// </summary>
    internal Command CreateCommand()
    {
        Parameter<int> frames = new("--frames", "How many frames in a row the capture holds", 1);

        return new Command(
            "render-doc",
            "Captures the next frames with RenderDoc, when RenderDoc started Magic, into Captures/ beside Magic",
            arguments => Capture(arguments.Get(frames))
        )
        {
            Parameters = [frames],
        };
    }

    // Asks RenderDoc to capture the next frames frames that the window presents, or says why it
    // cannot.
    private Result<JsonObject?> Capture(int frames)
    {
        if (_api is null)
        {
            _log.Info("RenderDoc is not attached, so nothing was captured: start Magic from RenderDoc to capture.");

            return Command.Done;
        }

        if (!_hasWindow)
        {
            return Result.Failure(
                "render-doc captured nothing: RenderDoc captures the frames that a window presents, and this run has none."
            );
        }

        if (frames < 1)
            return Result.Failure($"render-doc --frames {frames} took nothing: give 1 or more frames.");

        // RenderDoc makes the folder when it writes the capture.
        string name = _time.GetLocalNow().ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
        _api.Capture(_folders.RelativeToInstall("Captures", name), frames);

        return Command.Done;
    }
}
