using System.Runtime.InteropServices;
using Magic.CLI;
using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;

namespace Magic.Development;

/// <summary>
/// The host of a development build: the real clock, disk and console, and the gems loaded from their assemblies.
/// </summary>
internal sealed class DevelopmentHost : IHost
{
    // A library is never freed, so the libraries outlast the runs.
    private readonly NativeLibraries _natives = new();

    private readonly NativePlatform _platform = new(
        RuntimeInformation.RuntimeIdentifier,
        OperatingSystem.IsWindows() ? ".dll"
            : OperatingSystem.IsMacOS() ? ".dylib"
            : ".so"
    );

    public TimeProvider Time => TimeProvider.System;

    public IFileSystem Files { get; } = new FileSystem();

    public Folders Folders { get; } =
        new(
            AppContext.BaseDirectory,
            BuildInfo.Resources.Length > 0 ? BuildInfo.Resources : null,
            IFileSystem.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Magic")
        );

    // A Release build, which a player runs, does not restart under the player.
#if RELEASE
    public bool CanRestart => false;
#else
    public bool CanRestart => true;
#endif

    public ITerminal OpenTerminal(App app, Log log) => new Terminal(app, log);

    // The project's code is a gem too, made after the gems that the project lists.
    public GemCode LoadGems(Project project, Log log)
    {
        (List<RegisteredGem> gems, Dictionary<string, CodeLoadContext> code) = GemRegistry.Load(
            Files,
            Folders,
            _natives,
            _platform,
            CodeDependencies.Read,
            project.Gems,
            project.FindCodePath(Files, Folders),
            log
        );

        return new GemCode(gems, () => Unload(code.Values));
    }

    public void Exit(int code) => Environment.Exit(code);

    private static void Unload(IEnumerable<CodeLoadContext> code)
    {
        foreach (CodeLoadContext context in code)
        {
            context.Unload();
        }
    }
}
