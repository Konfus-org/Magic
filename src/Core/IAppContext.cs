using Magic.CLI;
using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;

namespace Magic;

/// <summary>
/// Where the app runs: the clock, the disk and the console of its machine, and where the code of the gems comes from.
/// </summary>
/// <remarks>
/// A development build gives the real machine, and loads each gem from its assembly. A test gives fakes.
/// </remarks>
internal interface IAppContext
{
    TimeProvider Time { get; }

    IFileSystem Files { get; }

    Folders Folders { get; }

    /// <summary>
    /// Whether a developer runs the app, not a player. Only then, a new value of a setting that requires a restart
    /// restarts the run.
    /// </summary>
    bool IsDebug { get; }

    /// <summary>
    /// Opens the terminal of the process. The app ends it.
    /// </summary>
    ITerminal OpenTerminal(App app, Log log);

    /// <summary>
    /// Loads the code of the gems that <paramref name="project"/> lists, and of the project itself.
    /// </summary>
    LoadedGems LoadGems(Project project, Log log);

    /// <summary>
    /// Ends the process at once, with <paramref name="code"/>.
    /// </summary>
    void Exit(int code);
}
