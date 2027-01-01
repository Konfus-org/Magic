using Magic.Files;
using Magic.Gem;
using Magic.Media.Pipeline;

namespace Magic.Testing;

/// <summary>
/// Where a test runs an app: a clock that the test moves, a disk in memory, a terminal that the test types into, and
/// the gems that the test registers.
/// </summary>
internal sealed class FakeContext
{
    public FakeContext()
        : this(new MemoryFileSystem()) { }

    public FakeContext(MemoryFileSystem files)
    {
        Files = files;

        // Core's components are assets of its Resources folder, so the disk in memory gets the ones of the real
        // folder, each with its real id. Only the id is read, so each file is empty.
        FileSystem disk = new();
        string components = IFileSystem.Combine(BuildInfo.Resources, "Components");
        foreach (string sidecar in disk.EnumerateFiles(components, $"*{IndexedFile.Sidecar}", false).Value ?? [])
        {
            string file = IFileSystem.Combine(Folders.Resources, "Components", sidecar[(components.Length + 1)..]);
            files.WriteText(file[..^IndexedFile.Sidecar.Length], string.Empty);
            files.WriteBytes(file, disk.ReadBytes(sidecar).Value ?? []);
        }
    }

    public FakeTime Time { get; } = new();

    public MemoryFileSystem Files { get; }

    public Folders Folders { get; } = TestFolders.Create();

    public FakeTerminal Terminal { get; } = new();

    /// <summary>
    /// What makes the gems of each run, in the order that the run makes them.
    /// </summary>
    public List<Func<LoadedGem>> Gems { get; } = [];

    /// <summary>
    /// An app that runs here, started with <paramref name="commandLine"/>.
    /// </summary>
    public App CreateApp(params string[] commandLine) =>
        new(commandLine, new AppContext(Time, Files, Folders, IsDebug: true, Gems, Terminal));
}
