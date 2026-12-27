using Magic.Events;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>screenshot</c> asks the renderer for a picture of the next frame, and ends when the file is there or failed.
/// </summary>
/// <remarks>
/// The line after it runs with the file there. The run of a test has no GPU provider, so Core gives each request its
/// failure.
/// </remarks>
public sealed class ScreenshotCommandTests
{
    [Fact]
    public void ScreenshotAsksForAPngNamedForTheTime()
    {
        List<string> asked = [];
        using CliRun cli = new(gem => gem.Update(_ => (in frame) => Keep(frame, asked)));

        cli.Enter("screenshot");

        Assert.Equal(["Magic/Screenshots/20000101-000000-0000000.png"], asked);
    }

    [Fact]
    public void ScreenshotWithTheHdrOptionAsksForAPfm()
    {
        List<string> asked = [];
        using CliRun cli = new(gem => gem.Update(_ => (in frame) => Keep(frame, asked)));

        cli.Enter("screenshot --hdr");

        Assert.Equal(["Magic/Screenshots/20000101-000000-0000000.pfm"], asked);
    }

    [Fact]
    public void AScreenshotThatFailedLetsTheNextLineRun()
    {
        using CliRun cli = new();
        cli.Terminal.Enter("screenshot");

        cli.Enter("query gems");

        Assert.Single(cli.Terminal.Results);
    }

    [Fact]
    public void TheSavedScreenshotIsAResultBeforeTheLineAfterItRuns()
    {
        List<string> saved = [];
        using CliRun cli = new(gem =>
            gem.Update(services =>
            {
                EventCoordinator events = services.Get<EventCoordinator>();

                return (in frame) => Save(frame, events, saved);
            })
        );
        cli.Terminal.Enter("screenshot");

        cli.Enter("query gems");

        Assert.Equal(Assert.Single(saved), cli.Terminal.Results[0]);
    }

    [Fact]
    public void ASavedScreenshotLetsTheNextLineRun()
    {
        using CliRun cli = new(gem =>
            gem.Update(services =>
            {
                EventCoordinator events = services.Get<EventCoordinator>();

                return (in frame) => Save(frame, events, []);
            })
        );
        cli.Terminal.Enter("screenshot");

        cli.Enter("query gems");

        Assert.Equal(2, cli.Terminal.Results.Count);
    }

    [Fact]
    public void ARunWithNoGpuProviderSaysThatTheScreenshotFailed()
    {
        List<string> failed = [];
        using CliRun cli = new(gem =>
            gem.Update(_ =>
                (in frame) =>
                {
                    foreach (ScreenshotFailed failure in frame.Events.Get<ScreenshotFailed>())
                    {
                        failed.Add(failure.Path);
                    }
                }
            )
        );

        cli.Enter("screenshot");

        Assert.Equal(["Magic/Screenshots/20000101-000000-0000000.png"], failed);
    }

    // Stands in for the renderer: it says that it saved each screenshot that the frame asks for. Core gives the
    // failure of the same request in the same frame, and the command reads what was saved first.
    private static void Save(in Frame frame, EventCoordinator events, List<string> saved)
    {
        foreach (ScreenshotRequested request in frame.Events.Get<ScreenshotRequested>())
        {
            saved.Add(request.Path);
            events.Publish(new ScreenshotSaved(request.Path));
        }
    }

    // Keeps the path of each screenshot that the frame asks for.
    private static void Keep(in Frame frame, List<string> asked)
    {
        foreach (ScreenshotRequested request in frame.Events.Get<ScreenshotRequested>())
        {
            asked.Add(request.Path);
        }
    }
}
