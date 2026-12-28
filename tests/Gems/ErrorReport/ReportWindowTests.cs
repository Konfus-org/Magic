using Xunit;

namespace Magic.ErrorReport.Tests;

/// <summary>
/// The steps of a report: the window that asks, the capture under the notice, and the world and the input as they were.
/// </summary>
public sealed class ReportWindowTests
{
    [Fact]
    public void TheKeyOpensTheWindow()
    {
        using ReportRun report = new();
        report.Input.Press(report.Settings.Key);

        report.Update();

        Assert.Equal(["Error Report"], report.UI.Windows);
    }

    [Fact]
    public void TheKeyDoesNothingWhileTheDebugUIIsHidden()
    {
        using ReportRun report = new();
        report.UI.IsEnabled = false;
        report.Input.Press(report.Settings.Key);

        report.Update();

        Assert.False(report.World.IsPaused);
    }

    [Fact]
    public void TheNoteHoldsWhatTheUserTypedIntoTheWindow()
    {
        using ReportRun report = new();
        Task written = report.Window.OpenAsync(null);
        report.UI.Type("Summary", "it broke");
        report.UI.Type("Description", "I opened the door.");
        report.UI.Click("Create");

        report.Finish(written);

        Assert.Equal("Summary: it broke\n\nDescription:\nI opened the door.\n", ReadNote(report));
    }

    [Fact]
    public void ReportWithASummaryWritesTheReport()
    {
        using ReportRun report = new();

        report.Enter("report it broke");

        Assert.Equal("Summary: it broke\n\nDescription:\n\n", ReadNote(report));
    }

    [Fact]
    public void ReportWithASummaryOpensNoWindow()
    {
        using ReportRun report = new();

        report.Enter("report it broke");

        Assert.Empty(report.UI.Windows);
    }

    [Fact]
    public void ReportWithNoSummaryOpensTheWindow()
    {
        using ReportRun report = new();
        report.UI.Close("Error Report");

        report.Enter("report");

        Assert.Equal(["Error Report"], report.UI.Windows);
    }

    [Fact]
    public void WithNoDebugUIAReportWithNoSummaryIsWrittenAtOnce()
    {
        using ReportRun report = new(hasUI: false);

        report.Finish(report.Window.OpenAsync(null));

        Assert.Single(report.Zips);
    }

    [Fact]
    public void AWindowThatTheUserClosesWritesNoReport()
    {
        using ReportRun report = new();
        Task closed = report.Window.OpenAsync(null);
        report.UI.Close("Error Report");

        report.Finish(closed);

        Assert.Empty(report.Zips);
    }

    [Fact]
    public void TheWorldPausesWhileTheWindowAsks()
    {
        using ReportRun report = new();

        _ = report.Window.OpenAsync(null);

        Assert.True(report.World.IsPaused);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheWorldIsAsItWasAfterTheReport(bool wasPaused)
    {
        using ReportRun report = new();
        report.World.IsPaused = wasPaused;

        report.Finish(report.Window.OpenAsync("it broke"));

        Assert.Equal(wasPaused, report.World.IsPaused);
    }

    [Fact]
    public void TheWorldRunsOnAfterTheUserClosesTheWindow()
    {
        using ReportRun report = new();
        Task closed = report.Window.OpenAsync(null);
        report.UI.Close("Error Report");

        report.Finish(closed);

        Assert.False(report.World.IsPaused);
    }

    [Fact]
    public void AllInputIsBlockedDuringTheCapture()
    {
        using ReportRun report = new() { IsDrawing = false };

        _ = report.Window.OpenAsync("it broke");

        Assert.True(report.Input.IsBlocked);
    }

    [Fact]
    public void TheInputIsFreeAgainAfterTheReport()
    {
        using ReportRun report = new();

        report.Finish(report.Window.OpenAsync("it broke"));

        Assert.False(report.Input.IsBlocked);
    }

    [Fact]
    public void ANoticeShowsDuringTheCapture()
    {
        using ReportRun report = new() { IsDrawing = false };
        _ = report.Window.OpenAsync("it broke");

        report.Update();

        Assert.Single(report.UI.Notices);
    }

    [Fact]
    public void ASecondReportEndsAtOnceWhileOneIsOpen()
    {
        using ReportRun report = new();
        _ = report.Window.OpenAsync(null);

        Task second = report.Window.OpenAsync("it broke");

        Assert.True(second.IsCompletedSuccessfully);
    }

    [Fact]
    public void ASecondReportWarnsWhileOneIsOpen()
    {
        using ReportRun report = new();
        _ = report.Window.OpenAsync(null);

        _ = report.Window.OpenAsync("it broke");

        Assert.Contains(
            report.Run.Logged.Messages,
            static line => line.Contains("open already", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void ACaptureThatFailsIsLoggedWithTheReason()
    {
        using ReportRun report = new();
        report.Run.Files.IsFull = true;

        report.Finish(report.Window.OpenAsync("it broke"));

        Assert.Contains(
            report.Run.Logged.Messages,
            static line => line.Contains("the disk is full", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void AnExitWaitsForTheReport()
    {
        using ReportRun report = new() { IsDrawing = false };
        _ = report.Window.OpenAsync("it broke");

        report.Run.Get<App>().Exit();

        Assert.False(report.Run.Get<App>().Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void AnExitGoesOnOnceTheReportIsWritten()
    {
        using ReportRun report = new();
        Task written = report.Window.OpenAsync("it broke");
        report.Run.Get<App>().Exit();

        report.Finish(written);

        Assert.True(report.Run.Get<App>().Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheEndOfTheGemDuringACaptureGivesTheWorldBack()
    {
        using ReportRun report = new() { IsDrawing = false };
        _ = report.Window.OpenAsync("it broke");

        report.Window.Dispose();

        Assert.False(report.World.IsPaused);
    }

    [Fact]
    public void TheEndOfTheGemDuringACaptureFreesTheInput()
    {
        using ReportRun report = new() { IsDrawing = false };
        _ = report.Window.OpenAsync("it broke");

        report.Window.Dispose();

        Assert.False(report.Input.IsBlocked);
    }

    [Fact]
    public void TheEndOfTheGemWhileTheWindowAsksCancelsTheReport()
    {
        using ReportRun report = new();
        Task asked = report.Window.OpenAsync(null);

        report.Window.Dispose();

        // The task ends on another thread.
        report.Run.UpdateUntil(() => asked.IsCompleted);
        Assert.True(asked.IsCanceled);
    }

    private static string ReadNote(ReportRun report) => report.ReadZip(Assert.Single(report.Zips))["note.txt"];
}
