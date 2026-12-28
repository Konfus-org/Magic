using Magic.CLI;
using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;

namespace Magic.Testing;

/// <summary>
/// The host of a test: a clock that the test moves, a disk in memory, a terminal that the test types into, and the
/// gems that the test gives.
/// </summary>
internal sealed class TestHost(MemoryFileSystem files) : IHost
{
    public TestHost()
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
    /// The code that the process was to end with at once, which a test does not do. Null before.
    /// </summary>
    public int? ExitCode { get; private set; }

    public bool CanRestart => true;

    TimeProvider IHost.Time => Time;

    IFileSystem IHost.Files => files;

    public ITerminal OpenTerminal(App app, Log log) => Terminal;

    public GemCode LoadGems(Project project, Log log) => new(Gems, static () => { });

    public void Exit(int code) => ExitCode = code;
}
