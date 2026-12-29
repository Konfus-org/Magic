using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;

namespace Magic.Development;

/// <summary>
/// Gives each run its gems: the linked gems as they are, else the gems of the project, loaded new from disk.
/// </summary>
/// <remarks>
/// A load from disk is what lets a restart run the code of a gem as it was built last.
/// </remarks>
internal sealed class GemLoader(IFileSystem files, Folders folders, IReadOnlyList<RegisteredGem>? linked)
{
    // A library is never freed, so the libraries outlast the runs.
    private readonly NativeLibraries _natives = new();

    private readonly NativePlatform _platform = new(
        RuntimeInformation.RuntimeIdentifier,
        OperatingSystem.IsWindows() ? ".dll"
            : OperatingSystem.IsMacOS() ? ".dylib"
            : ".so"
    );

    // The project's code is a gem too, made after the gems that the project lists.
    public LoadedGems Load(Project project, Log log)
    {
        if (linked is not null)
            return new LoadedGems(linked, static () => { });

        (List<RegisteredGem> gems, Dictionary<string, CodeLoadContext> code) = GemRegistry.Load(
            files,
            folders,
            _natives,
            _platform,
            CodeDependencies.Read,
            project.Gems,
            project.FindCodePath(files, folders),
            log
        );

        return new LoadedGems(
            gems,
            () =>
            {
                foreach (CodeLoadContext context in code.Values)
                {
                    context.Unload();
                }
            }
        );
    }
}
