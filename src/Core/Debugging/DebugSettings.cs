using System.ComponentModel;
using Magic.Projects;

namespace Magic.Debugging;

/// <summary>
/// Process-wide settings for Core's debug behavior.
/// </summary>
[Category("Debug")]
public sealed class DebugSettings : ISettings
{
    /// <summary>
    /// The lowest level that the log prints. It defaults to <see cref="Log.Level.Info"/>.
    /// </summary>
    public Log.Level Verbosity
    {
        get;
        set
        {
            field = value;
            Log.MinLevel = value;
        }
    } = Log.MinLevel;

    /// <summary>
    /// Whether the process exits with code 2 once an error is logged. It defaults to false.
    /// </summary>
    public bool IsErrorFatal { get; set; }
}
