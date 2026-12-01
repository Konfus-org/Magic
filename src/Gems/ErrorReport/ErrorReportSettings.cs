using System.ComponentModel;
using Magic.Configuration;
using Magic.Input;

namespace Magic.ErrorReport;

/// <summary>
/// The key that opens the report window, where the reports go, and what each report holds.
/// </summary>
[Category("ErrorReport")]
public sealed class ErrorReportSettings : ISettings
{
    /// <summary>
    /// The key that takes the screenshots and then opens the report window.
    /// </summary>
    public Control Key { get; set; } = Control.KeyF8;

    /// <summary>
    /// The folder that the reports go in. Empty for <c>Magic/Bug Reports</c> in the user's local application data.
    /// </summary>
    public string Folder { get; set; } = string.Empty;

    /// <summary>
    /// Whether a report also holds the frame's light before the exposure, as a PFM. It is about 25 MB at 1080p.
    /// </summary>
    public bool IncludesHdrScreenshot { get; set; } = true;

    /// <summary>
    /// Whether the folder opens in the OS's file manager when a report is written.
    /// </summary>
    public bool OpensFolder { get; set; } = true;
}
