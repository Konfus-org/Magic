using Magic.CLI;
using Magic.Files;
using Magic.Gem;

namespace Magic;

/// <summary>
/// Where the app runs: the clock and the disk of its machine, where its folders are, where the code of its gems comes
/// from, and who runs it.
/// </summary>
/// <remarks>
/// <c>IsDebug</c> says that a developer runs the app, not a player. Only then, a new value of a setting that requires
/// a restart restarts the run.
/// </remarks>
internal sealed record AppContext(
    TimeProvider Time,
    IFileSystem Files,
    Folders Folders,
    IGemLoader GemLoader,
    bool IsDebug
)
{
    /// <summary>
    /// The terminal in place of the console, which a test gives. Null for the console.
    /// </summary>
    public ITerminal? Terminal { get; init; }
}
