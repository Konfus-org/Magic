using System.Globalization;
using Magic.Events;
using Magic.Files;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>screenshot</c>: asks the part that draws the frame to save the next frame as a PNG under <c>Screenshots/</c>
/// beside Magic; with <c>--hdr</c>, its lit light before the exposure, as a PFM.
/// </summary>
internal sealed class ScreenshotCommand(App app, IFileSystem files, EventCoordinator events)
{
    /// <summary>
    /// The folder that a screenshot goes in, beside Magic.
    /// </summary>
    public static string GetFolder(IFileSystem files) => files.Combine(AppContext.BaseDirectory, "Screenshots");

    [ConsoleCommand("screenshot", "Saves what the next frame draws as a PNG under Screenshots/ beside Magic")]
    public void RequestScreenshot(
        [Option("--hdr", "Save the frame's lit light before the exposure, in linear floats, as a PFM")] bool hdr = false
    )
    {
        if (!CommandLookups.IsProjectOpen(app, "screenshot"))
            return;

        string name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
        string path = files.Combine(GetFolder(files), $"{name}.{(hdr ? "pfm" : "png")}");
        events.Publish(new ScreenshotRequested(path));
    }
}
