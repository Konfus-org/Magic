using Magic.Input;

namespace Magic.ErrorReport;

/// <summary>
/// The key that opens the report window, where the reports go, and what each report holds.
/// </summary>
public sealed class ErrorReportSettings
{
    /// <summary>
    /// The key that opens the report window, which asks what is wrong before the report captures.
    /// </summary>
    public Control Key { get; set; } = Control.KeyF8;

    /// <summary>
    /// The folder that the reports go in; empty for <c>Magic/Error Reports</c> in the user's local application data.
    /// </summary>
    public string Folder { get; set; } = string.Empty;

    /// <summary>
    /// Whether a report also holds the frame's light before the exposure, as a PFM.
    /// </summary>
    /// <remarks>
    /// It is about 25 MB at 1080p.
    /// </remarks>
    public bool IsHdrScreenshotIncluded { get; set; } = true;

    /// <summary>
    /// Whether a report also holds a PNG of each debug view, and of the finished picture when a debug view shows.
    /// </summary>
    /// <remarks>
    /// The window shows each view for a moment while the report takes them.
    /// </remarks>
    public bool IsEachDebugViewIncluded { get; set; } = true;

    /// <summary>
    /// Whether the folder opens in the OS's file manager when a report is written.
    /// </summary>
    public bool IsFolderOpened { get; set; } = true;
}
