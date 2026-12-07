using System.ComponentModel;
using Magic.Debugging;
using Magic.Projects;

namespace Magic;

/// <summary>
/// What the console sets and reads of how the app runs, under the path <c>App</c>.
/// </summary>
[Category("App")]
internal interface IRunOptions : ISettings
{
    /// <summary>
    /// Whether the process exits with 2 once an error is logged.
    /// </summary>
    bool ShouldExitOnError { get; set; }

    /// <summary>
    /// The lowest level that the log prints, as <c>--verbosity</c> sets it.
    /// </summary>
    Log.Level Verbosity { get; set; }
}
