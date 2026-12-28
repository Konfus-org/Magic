using Magic.CLI;
using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;

namespace Magic;

/// <summary>
/// What only the program that starts Magic can give the app: the machine that it runs on, and the code of the gems.
/// </summary>
/// <remarks>
/// The development host gives the real clock, disk and console, and loads each gem from its assembly. A test gives
/// fakes.
/// </remarks>
internal interface IHost
{
    TimeProvider Time { get; }

    IFileSystem Files { get; }

    Folders Folders { get; }

    /// <summary>
    /// Whether a new value of a setting that requires a restart restarts the run.
    /// </summary>
    bool CanRestart { get; }

    /// <summary>
    /// Opens the terminal of the process. The app ends it.
    /// </summary>
    ITerminal OpenTerminal(App app, Log log);

    /// <summary>
    /// Loads the code of the gems that <paramref name="project"/> lists, and of the project itself.
    /// </summary>
    GemCode LoadGems(Project project, Log log);

    /// <summary>
    /// Ends the process at once, with <paramref name="code"/>.
    /// </summary>
    void Exit(int code);
}
