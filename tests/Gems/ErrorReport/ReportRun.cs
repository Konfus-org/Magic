using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using Magic.Debugging;
using Magic.Events;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Media;
using Magic.Platform;
using Magic.Setting;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.ErrorReport.Tests;

/// <summary>
/// A run with the parts of the gem, whose renderer writes each screenshot that is asked for as the key of the view that
/// it draws. As the real one, it is a frame behind the game.
/// </summary>
/// <remarks>
/// A capture waits on the clock of the run. While it waits, each frame moves the clock on, so that it never waits for
/// a real time.
/// </remarks>
internal sealed class ReportRun : Disposable
{
    public const string LogPath = "Logs/Test.log";

    private readonly CliRun _cli;

    // The view that showed in the frame before, which the renderer still draws: null before the first frame.
    private string? _drawnView;

    public ReportRun(ImmutableArray<TestAsset> assets = default, bool hasUI = true, string? logPath = null)
    {
        _cli = new CliRun(assets.IsDefault ? [] : assets, Scene.Register, Register);
        Track(_cli);

        // One screenshot is enough for the tests that do not ask for more.
        Settings.IsHdrScreenshotIncluded = false;
        Settings.IsEachDebugViewIncluded = false;

        void Register(GemDescription gem) =>
            gem.Settings(JsonTypes.Default.ErrorReportSettings, "Debug.ErrorReport")
                .DebugView(static _ => new DebugView("Output", "Depth", "How far each pixel is."))
                .DebugView(static _ => new DebugView("Output", "Normals", "Where each pixel faces."))
                .Provides(services => new ErrorReportWriter(
                    services.Get<ErrorReportSettings>(),
                    services.Get<App>(),
                    services.Get<World>(),
                    services.Get<Assets>(),
                    services.Get<Settings>(),
                    services.Get<IFileSystem>(),
                    services.Get<Folders>(),
                    services.Get<JsonDialect>(),
                    services.Get<EventCoordinator>(),
                    services.Get<DebugViews>(),
                    FileManager,
                    logPath,
                    new SystemDescription("Test OS", "Test64", "Test 1.0", 3),
                    services.Get<TimeProvider>(),
                    services.Get<Log>()
                ))
                .Provides(services => new ReportWindow(
                    services.Get<ErrorReportSettings>(),
                    services.Get<ErrorReportWriter>(),
                    services.Get<App>(),
                    services.Get<World>(),
                    hasUI ? UI : null,
                    Input,
                    services.Get<Log>()
                ))
                .Update(static services => services.Get<ErrorReportWriter>().Update)
                .Update(static services => services.Get<ReportWindow>().Update)
                .Update(_ => Draw)
                .Command(static services => services.Get<ReportWindow>().CreateCommand());
    }

    public TestRun Run => _cli.Run;

    public ErrorReportSettings Settings => Run.Get<ErrorReportSettings>();

    public ErrorReportWriter Writer => Run.Get<ErrorReportWriter>();

    public ReportWindow Window => Run.Get<ReportWindow>();

    public World World => Run.Get<World>();

    public DebugViews DebugViews => Run.Get<DebugViews>();

    public FakeDebugUI UI { get; } = new();

    public FakeInput Input { get; } = new();

    public FakeFileManager FileManager { get; } = new();

    /// <summary>
    /// Whether the renderer writes screenshots and the clock goes on. Off, a capture stays where it is.
    /// </summary>
    public bool IsDrawing { get; set; } = true;

    /// <summary>
    /// The paths of the zips in the folder that the reports go in when the settings name none.
    /// </summary>
    public IReadOnlyList<string> Zips =>
        Run.Files.EnumerateFiles(Run.Folders.RelativeToUser("Error Reports"), "*.zip", recursive: false).Value ?? [];

    public void Enter(string line) => _cli.Enter(line);

    /// <summary>
    /// Runs one frame of the update hooks.
    /// </summary>
    public void Update() => Run.Update(Run.CreateNextFrame());

    /// <summary>
    /// Runs frames until <paramref name="report"/> ends, and one more, in which the window sees that it ended.
    /// </summary>
    public void Finish(Task report)
    {
        Wait(report);
        Update();
    }

    /// <summary>
    /// Runs frames until <paramref name="work"/> ends, and throws what it threw.
    /// </summary>
    public void Wait(Task work)
    {
        Run.UpdateUntil(() => work.IsCompleted);
        if (work.Exception is { } failed)
            throw failed;
    }

    /// <summary>
    /// Captures a report and gives what it holds.
    /// </summary>
    public ReportContents Capture()
    {
        Task<Result<ReportContents>> capture = Writer.CaptureAsync(CancellationToken.None);
        Run.UpdateUntil(() => capture.IsCompleted);
        Result<ReportContents> captured = Run.Wait(capture);

        return captured.Value ?? throw new InvalidOperationException($"No report was captured: {captured.Error}");
    }

    /// <summary>
    /// The text of each file in the zip at <paramref name="path"/>, by its name there.
    /// </summary>
    public Dictionary<string, string> ReadZip(string path)
    {
        Dictionary<string, string> texts = [];
        using ZipArchive zip = OpenZip(path);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            using StreamReader reader = new(entry.Open());
            texts[entry.FullName] = reader.ReadToEnd();
        }

        return texts;
    }

    public ZipArchive OpenZip(string path) => new(new MemoryStream(Run.Files.ReadBytes(path).Value ?? []));

    // The renderer: it writes the view that it draws for each screenshot. The clock moves only while the capture waits for
    // it, so the capture cannot run out of time before the screenshot is there.
    private void Draw(in Frame frame)
    {
        if (!IsDrawing)
            return;

        foreach (ScreenshotRequested asked in frame.Events.Get<ScreenshotRequested>())
        {
            Run.Files.WriteText(asked.Path, _drawnView ?? DebugViews.Shown);
        }

        _drawnView = DebugViews.Shown;

        if (Run.Time.HasTimer)
            Run.Time.Advance(TimeSpan.FromMilliseconds(50));
    }

    /// <summary>
    /// A platform that keeps the files that it is told to show in the file manager.
    /// </summary>
    internal sealed class FakeFileManager : IPlatform
    {
        private readonly List<string> _revealed = [];

        public IReadOnlyList<string> Revealed => _revealed;

        public void Pump() { }

        public void RevealFile(string file) => _revealed.Add(file);
    }
}
