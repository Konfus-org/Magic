using Magic.CLI;
using Magic.Files;
using Magic.Gem;

namespace Magic;

/// <summary>
/// Where the app runs: the clock and the disk of its machine, where its folders are, who runs it, and what it runs
/// with.
/// </summary>
/// <remarks>
/// <para>
/// <c>IsDebug</c> says that a developer runs the app, not a player: only then, a new value of a setting that requires
/// a restart restarts the run.
/// </para>
/// <para>
/// <c>Gems</c> make the gems that are linked into the program, new for each run. With null, each run loads the gems
/// of its project from disk. <c>Terminal</c> is null for the console.
/// </para>
/// </remarks>
internal sealed record AppContext(
    TimeProvider Time,
    IFileSystem Files,
    Folders Folders,
    bool IsDebug,
    IReadOnlyList<Func<LoadedGem>>? Gems = null,
    ITerminal? Terminal = null
)
{
    /// <summary>
    /// The machine of a developer: the real clock and disk, the folders of the build, and the gems of the project
    /// from disk.
    /// </summary>
    public static AppContext CreateForDevelopment() =>
        new(
            TimeProvider.System,
            new FileSystem(),
            new Folders(
                System.AppContext.BaseDirectory,
                BuildInfo.Resources.Length > 0 ? BuildInfo.Resources : null,
                IFileSystem.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Magic")
            ),
            IsDebug: true
        );
}
