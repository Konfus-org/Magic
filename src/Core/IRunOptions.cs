using System.ComponentModel;
using Magic.Configuration;
using Magic.Debugging;

namespace Magic;

/// <summary>
/// What the console sets and reads of how the app runs, under the path <c>App</c>.
/// </summary>
[Category("App")]
internal interface IRunOptions : IRuntimeState
{
    /// <summary>
    /// Whether the process exits with 2 once an error is logged.
    /// </summary>
    bool ShouldExitOnError { get; set; }

    /// <summary>
    /// How much the log prints.
    /// </summary>
    Log.VerbosityLevel Verbosity { get; set; }
}
