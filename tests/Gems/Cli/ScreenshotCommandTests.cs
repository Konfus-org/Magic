using Magic.Events;
using Magic.Projects;
using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// <c>screenshot</c> asks the renderer for a picture of the next frame, and ends when the renderer wrote the file or
/// gave it up, so that the line after it runs with the file there.
/// </summary>
public sealed class ScreenshotCommandTests
{
    [Fact]
    public void ScreenshotAsksForAPng()
    {
        Renderer renderer = new();
        using CliRun cli = new(renderer.Register);

        cli.Enter("screenshot");

        Assert.EndsWith(".png", Assert.Single(renderer.Asked), StringComparison.Ordinal);
    }

    [Fact]
    public void ScreenshotWithTheHdrOptionAsksForAPfm()
    {
        Renderer renderer = new();
        using CliRun cli = new(renderer.Register);

        cli.Enter("screenshot --hdr");

        Assert.EndsWith(".pfm", Assert.Single(renderer.Asked), StringComparison.Ordinal);
    }

    [Fact]
    public void TheSavedScreenshotIsAResultBeforeTheLineAfterItRuns()
    {
        Renderer renderer = new();
        using CliRun cli = new(renderer.Register);
        cli.Terminal.Enter("screenshot");

        cli.Enter("query stats");

        Assert.Equal(renderer.Asked[0], cli.Terminal.Results[0]);
        Assert.Equal(2, cli.Terminal.Results.Count);
    }

    [Fact]
    public void AScreenshotThatFailedLetsTheNextLineRun()
    {
        Renderer renderer = new() { Fails = true };
        using CliRun cli = new(renderer.Register);
        cli.Terminal.Enter("screenshot");

        cli.Enter("query stats");

        Assert.Single(cli.Terminal.Results);
    }

    // Stands in for the renderer: it answers each request for a screenshot in the frame after the request.
    private sealed class Renderer
    {
        public List<string> Asked { get; } = [];

        public bool Fails { get; init; }

        public void Register(GemDescription gem) =>
            gem.Update(services =>
            {
                EventCoordinator events = services.Get<EventCoordinator>();

                return (in frame) => Answer(frame, events);
            });

        private void Answer(in Frame frame, EventCoordinator events)
        {
            foreach (ScreenshotRequested request in frame.Events.Get<ScreenshotRequested>())
            {
                Asked.Add(request.Path);
                if (Fails)
                    events.Publish(new ScreenshotFailed(request.Path, "The disk is full."));
                else
                    events.Publish(new ScreenshotSaved(request.Path));
            }
        }
    }
}
