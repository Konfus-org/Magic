using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.ErrorReport.Tests;

/// <summary>
/// What the writer captures of a run, and the zip that it makes of it, in a file system in memory.
/// </summary>
[Collection<ArchWorlds>]
public sealed class ErrorReportWriterTests
{
    [Fact]
    public void TheNameSaysWhereThePlayerStandsAndTheTimeOfTheClock()
    {
        using ReportRun report = new();
        CreatePlayer(report, new Vector3(1.5f, -2, 3));
        report.Run.Time.Advance(new TimeSpan(10, 15, 30));

        ReportContents contents = report.Capture();

        Assert.Equal("Error_NoDomain_1.5_-2.0_3.0_20000101-101530", contents.Name);
    }

    [Fact]
    public void TheNameHasTheOpenDomainInTheLettersThatEachOsTakes()
    {
        using ReportRun report = new([
            new TestAsset("Tree.prefab", Scene.TreeId, nameof(Prefab)),
            new TestAsset("My Yard.domain", Scene.YardId, nameof(Domain)),
        ]);
        OpenYard(report);

        ReportContents contents = report.Capture();

        Assert.StartsWith("Error_My_Yard_0.0_0.0_0.0_", contents.Name, StringComparison.Ordinal);
    }

    [Fact]
    public void TheReportGoesInTheFolderOfTheSettings()
    {
        using ReportRun report = new();
        report.Settings.Folder = "Reports";

        ReportContents contents = report.Capture();

        Assert.Equal("Reports", contents.Folder);
    }

    [Fact]
    public void TheFirstScreenshotIsTheViewThatShows()
    {
        using ReportRun report = new();
        report.DebugViews.Shown = "Output.Depth";

        ReportContents contents = report.Capture();

        Assert.Equal([("screenshot.png", "Output.Depth")], ReadScreenshots(report, contents));
    }

    [Fact]
    public void EachOtherViewHasAScreenshotOfItsOwnWhenTheSettingsAskForThem()
    {
        using ReportRun report = new();
        report.Settings.IsEachDebugViewIncluded = true;
        report.DebugViews.Shown = "Output.Depth";

        ReportContents contents = report.Capture();

        Assert.Equal(
            [
                ("screenshot.png", "Output.Depth"),
                ("views/Final.png", "Final"),
                ("views/Output.Normals.png", "Output.Normals"),
            ],
            ReadScreenshots(report, contents)
        );
    }

    [Fact]
    public void TheLightBeforeTheExposureIsAPfmWhenTheSettingsAskForIt()
    {
        using ReportRun report = new();
        report.Settings.IsHdrScreenshotIncluded = true;

        ReportContents contents = report.Capture();

        Assert.Equal(["screenshot.png", "screenshot.pfm"], contents.Screenshots.Select(static shot => shot.Entry));
    }

    [Fact]
    public void TheViewThatShowedComesBackAfterTheCapture()
    {
        using ReportRun report = new();
        report.Settings.IsEachDebugViewIncluded = true;
        report.DebugViews.Shown = "Output.Depth";

        report.Capture();

        Assert.Equal("Output.Depth", report.DebugViews.Shown);
    }

    [Fact]
    public void AScreenshotThatDoesNotComeIsLeftOut()
    {
        using ReportRun report = new() { IsDrawing = false };

        ReportContents contents = CaptureWithNoRenderer(report);

        Assert.Empty(contents.Screenshots);
    }

    [Fact]
    public void AScreenshotThatDoesNotComeWarnsWithItsName()
    {
        using ReportRun report = new() { IsDrawing = false };
        Lines lines = new();
        using Subscription sink = report.Run.Get<Log>().Register(lines);

        CaptureWithNoRenderer(report);

        Assert.Contains(
            lines.Messages,
            static line => line.Contains("has no screenshot.png", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void ACaptureThatIsCanceledDeletesItsWorkFolder()
    {
        using ReportRun report = new() { IsDrawing = false };
        report.Settings.Folder = "Reports";
        using CancellationTokenSource stop = new();
        Task<Result<ReportContents>> capture = report.Writer.CaptureAsync(stop.Token);

        stop.Cancel();

        report.Run.UpdateUntil(() => capture.IsCompleted);
        Assert.Empty(report.Run.Files.EnumerateDirectories("Reports").Value ?? []);
    }

    [Fact]
    public void ACaptureWithNoRoomForItsWorkFolderFailsWithTheReason()
    {
        using ReportRun report = new();
        report.Run.Files.IsFull = true;

        Result<ReportContents> captured = report.Run.Wait(report.Writer.CaptureAsync(CancellationToken.None));

        Assert.Contains("the disk is full", captured.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDetailsNameTheOpenDomain()
    {
        using ReportRun report = new(Scene.Assets);
        OpenYard(report);

        ReportContents contents = report.Capture();

        Assert.Equal("""["Yard"]""", contents.Details["domains"]?.ToJsonString());
    }

    [Fact]
    public void TheDetailsHoldWhereThePlayerStands()
    {
        using ReportRun report = new();
        CreatePlayer(report, new Vector3(1.5f, -2, 3));

        ReportContents contents = report.Capture();

        Assert.Equal("[1.5,-2,3]", contents.Details["player"]?["position"]?.ToJsonString());
    }

    [Fact]
    public void TheDetailsHoldTheValueOfEachSetting()
    {
        using ReportRun report = new();
        report.Settings.Folder = "Reports";

        ReportContents contents = report.Capture();

        Assert.Equal("Reports", (string?)contents.Details["settings"]?["Debug.ErrorReport.Folder"]);
    }

    [Fact]
    public void TheDetailsDescribeTheMachine()
    {
        using ReportRun report = new();

        ReportContents contents = report.Capture();

        Assert.Equal(
            """{"os":"Test OS","architecture":"Test64","runtime":"Test 1.0","processors":3}""",
            contents.Details["system"]?.ToJsonString()
        );
    }

    [Fact]
    public void TheDetailsSayHowHighTheSunStands()
    {
        using ReportRun report = new();
        Transform down = new() { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 6) };
        report.World.Create([down, new DirectionalLight { Intensity = 4 }]);

        ReportContents contents = report.Capture();

        Assert.Equal(30, (float?)contents.Details["lights"]?[0]?["elevationDegrees"] ?? 0, tolerance: 0.01f);
    }

    [Fact]
    public void TheZipHoldsTheDetailsTheNoteTheLogAndTheScreenshots()
    {
        using ReportRun report = new(logPath: ReportRun.LogPath);
        report.Run.Files.WriteText(ReportRun.LogPath, "a line");
        ReportContents contents = CreateContents(report);

        Write(report, contents, "it broke");

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["report.json"] = """{"project":"Cabin"}""",
                ["note.txt"] = "it broke",
                ["Test.log"] = "a line",
                ["views/Final.png"] = "pixels",
            },
            ReadZipWithPlainJson(report, "Reports/Error.zip")
        );
    }

    [Fact]
    public void ARunWithNoLogFileHasNoneInTheZip()
    {
        using ReportRun report = new();
        ReportContents contents = CreateContents(report);

        Write(report, contents, "it broke");

        Assert.Equal(["report.json", "note.txt", "views/Final.png"], report.ReadZip("Reports/Error.zip").Keys);
    }

    [Fact]
    public void TheFilesInTheZipHaveTheTimeOfTheClock()
    {
        using ReportRun report = new();
        ReportContents contents = CreateContents(report);
        report.Run.Time.Advance(new TimeSpan(10, 15, 30));

        Write(report, contents, "it broke");

        using ZipArchive zip = report.OpenZip("Reports/Error.zip");
        Assert.All(
            zip.Entries,
            static entry => Assert.Equal(new DateTime(2000, 1, 1, 10, 15, 30), entry.LastWriteTime.DateTime)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheWorkFolderGoesWhetherOrNotTheZipIsWritten(bool isFull)
    {
        using ReportRun report = new();
        ReportContents contents = CreateContents(report);
        report.Run.Files.IsFull = isFull;

        Write(report, contents, "it broke");

        Assert.False(report.Run.Files.DirectoryExists(contents.WorkFolder));
    }

    [Fact]
    public void AZipThatIsNotWrittenIsLoggedWithTheReason()
    {
        using ReportRun report = new();
        ReportContents contents = CreateContents(report);
        report.Run.Files.IsFull = true;
        Lines lines = new();
        using Subscription sink = report.Run.Get<Log>().Register(lines);

        Write(report, contents, "it broke");

        Assert.Contains(lines.Messages, static line => line.Contains("the disk is full", StringComparison.Ordinal));
    }

    [Fact]
    public void ALogThatCannotBeReadIsLoggedInPlaceOfTheReport()
    {
        using ReportRun report = new(logPath: ReportRun.LogPath);
        ReportContents contents = CreateContents(report);
        Lines lines = new();
        using Subscription sink = report.Run.Get<Log>().Register(lines);

        Write(report, contents, "it broke");

        Assert.Contains(lines.Messages, static line => line.Contains(ReportRun.LogPath, StringComparison.Ordinal));
    }

    [Fact]
    public void TheFileManagerShowsTheZipWhenTheSettingsAskForIt()
    {
        using ReportRun report = new();
        report.Settings.IsFolderOpened = true;
        ReportContents contents = CreateContents(report);

        Write(report, contents, "it broke");

        Assert.Equal([IFileSystem.Combine("Reports", "Error.zip")], report.FileManager.Revealed);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void TheFileManagerShowsNothingWhenItIsOffOrTheZipIsNotWritten(bool isFolderOpened, bool isFull)
    {
        using ReportRun report = new();
        report.Settings.IsFolderOpened = isFolderOpened;
        ReportContents contents = CreateContents(report);
        report.Run.Files.IsFull = isFull;

        Write(report, contents, "it broke");

        Assert.Empty(report.FileManager.Revealed);
    }

    // Captures while nothing writes the screenshot, up to the end of the 15 s that the capture waits for it.
    private static ReportContents CaptureWithNoRenderer(ReportRun report)
    {
        Task<Result<ReportContents>> capture = report.Writer.CaptureAsync(CancellationToken.None);
        report.Run.UpdateUntil(() => report.Run.Time.HasTimer);
        report.Run.Time.Advance(TimeSpan.FromSeconds(16));

        return report.Run.Wait(capture).Value ?? throw new InvalidOperationException("No report was captured.");
    }

    // A report with one screenshot, as a capture leaves it: the screenshot is in the work folder.
    private static ReportContents CreateContents(ReportRun report)
    {
        Screenshot screenshot = new("Reports/Error/Final.png", "views/Final.png");
        report.Run.Files.WriteText(screenshot.Path, "pixels");

        return new ReportContents("Error", "Reports", [screenshot], new JsonObject { ["project"] = "Cabin" });
    }

    private static void CreatePlayer(ReportRun report, Vector3 position)
    {
        Tags tags = default;
        tags.Add(Tag.Player);
        report.World.Create([new Transform { Position = position }, tags]);
    }

    private static void OpenYard(ReportRun report) =>
        report.Wait(report.World.OpenAsync(new AssetHandle<Domain>(Scene.YardId), null, CancellationToken.None));

    // The name in the zip and the text of each screenshot in the work folder.
    private static IEnumerable<(string Entry, string View)> ReadScreenshots(
        ReportRun report,
        ReportContents contents
    ) =>
        contents.Screenshots.Select(shot =>
            (shot.Entry, string.Concat(report.Run.Files.ReadLines(shot.Path).Value ?? []))
        );

    // The files of the zip, with report.json on one line.
    private static Dictionary<string, string> ReadZipWithPlainJson(ReportRun report, string path)
    {
        Dictionary<string, string> texts = report.ReadZip(path);
        texts["report.json"] = JsonNode.Parse(texts["report.json"])?.ToJsonString() ?? string.Empty;

        return texts;
    }

    private static void Write(ReportRun report, ReportContents contents, string note) =>
        report.Wait(report.Writer.WriteAsync(contents, note, CancellationToken.None));
}
