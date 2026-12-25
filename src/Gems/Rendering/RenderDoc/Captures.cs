using System.CommandLine;
using System.Globalization;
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
    private readonly RenderDocApi? _api = RenderDocApi.Find();

    private readonly bool _hasWindow;

    // The capture files that the log names already.
    private int _logged;

    internal Captures(bool hasWindow)
    {
        _hasWindow = hasWindow;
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
                ProcessLog.One.Info($"RenderDoc wrote the capture {captured.Value}");
            else
                ProcessLog.One.Error($"The capture was not written: {captured.Error}");
        }
    }

    /// <summary>
    /// <c>render-doc</c>, which runs <see cref="Capture"/>.
    /// </summary>
    internal Command CreateCommand()
    {
        Option<int> frames = new("--frames")
        {
            Description = "How many frames in a row the capture holds",
            DefaultValueFactory = _ => 1,
        };
        Command command = new(
            "render-doc",
            "Captures the next frames with RenderDoc, when RenderDoc started Magic, into Captures/ beside Magic"
        )
        {
            frames,
        };
        command.SetAction(parsed => Capture(parsed.GetRequiredValue(frames)));

        return command;
    }

    // Asks RenderDoc to capture the next frames frames that the window presents, or logs why it
    // cannot.
    private void Capture(int frames)
    {
        if (_api is null)
        {
            ProcessLog.One.Info(
                "RenderDoc is not attached, so nothing was captured: start Magic from RenderDoc to capture."
            );

            return;
        }

        if (!_hasWindow)
        {
            ProcessLog.One.Error(
                "render-doc captured nothing: RenderDoc captures the frames that a window presents, and this run has none."
            );

            return;
        }

        if (frames < 1)
        {
            ProcessLog.One.Error($"render-doc --frames {frames} took nothing: give 1 or more frames.");

            return;
        }

        // RenderDoc makes the folder when it writes the capture.
        string name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
        _api.Capture(Folders.RelativeToInstall("Captures", name), frames);
    }
}
