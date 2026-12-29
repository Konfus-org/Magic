using Magic.Setting;

namespace Magic.Debugging;

/// <summary>
/// The settings of the log file of the process.
/// </summary>
public sealed class LogFileSettings
{
    /// <summary>
    /// Whether the process writes its log to a file.
    /// </summary>
    [Restart]
    public bool Enabled { get; set; } = true;
}
