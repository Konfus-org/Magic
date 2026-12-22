using System.CommandLine;
using System.Globalization;
using Magic.Events;
using Magic.Files;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>screenshot</c>: asks the part that draws the frame to save the next frame as a PNG under <c>Screenshots/</c>
/// beside Magic; with <c>--hdr</c>, its lit light before the exposure, as a PFM.
/// </summary>
internal sealed class ScreenshotCommand(App app, EventCoordinator events)
{
    /// <summary>
    /// The folder that a screenshot goes in, beside Magic.
    /// </summary>
    public static string GetFolder() => IFileSystem.Combine(AppContext.BaseDirectory, "Screenshots");

    /// <summary>
    /// <c>screenshot</c>, which runs <see cref="RequestScreenshot"/>.
    /// </summary>
    internal Command Create()
    {
        Option<bool> hdr = new("--hdr")
        {
            Description = "Save the frame's lit light before the exposure, in linear floats, as a PFM",
            DefaultValueFactory = _ => false,
        };
        Command command = new("screenshot", "Saves what the next frame draws as a PNG under Screenshots/ beside Magic")
        {
            hdr,
        };
        command.SetAction(parsed => RequestScreenshot(parsed.GetRequiredValue(hdr)));

        return command;
    }

    private void RequestScreenshot(bool hdr)
    {
        if (!CommandLookups.IsProjectOpen(app, "screenshot"))
            return;

        string name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
        string path = IFileSystem.Combine(GetFolder(), $"{name}.{(hdr ? "pfm" : "png")}");
        events.Publish(new ScreenshotRequested(path));
    }
}
