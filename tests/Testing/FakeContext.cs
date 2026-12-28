using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;

namespace Magic.Testing;

/// <summary>
/// Where a test runs an app: a clock that the test moves, a disk in memory, a terminal that the test types into, and
/// the gems that the test registers.
/// </summary>
internal sealed class FakeContext(MemoryFileSystem files) : IGemLoader
{
    public FakeContext()
        : this(new MemoryFileSystem()) { }

    public FakeTime Time { get; } = new();

    public MemoryFileSystem Files => files;

    public Folders Folders { get; } = TestFolders.Create();

    public FakeTerminal Terminal { get; } = new();

    /// <summary>
    /// The gems of each run, in the order that the run makes them.
    /// </summary>
    public List<RegisteredGem> Gems { get; } = [];

    /// <summary>
    /// An app that runs here, started with <paramref name="commandLine"/>.
    /// </summary>
    public App CreateApp(params string[] commandLine) =>
        new(commandLine, new AppContext(Time, files, Folders, this, Terminal, IsDebug: true));

    public LoadedGems Load(Project project, Log log) => new(Gems, static () => { });
}
