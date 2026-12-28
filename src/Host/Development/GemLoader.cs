using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;

namespace Magic.Development;

/// <summary>
/// Loads the gems of a run from their assemblies, each in a context that unloads when the run ends.
/// </summary>
internal sealed class GemLoader(IFileSystem files, Folders folders) : IGemLoader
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
