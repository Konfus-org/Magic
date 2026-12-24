using Magic.Events;
using Magic.Projects;
using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// <c>screenshot</c> asks the renderer for a picture of the next frame, and ends when the renderer wrote the file or
/// gave it up, so that the line after it runs with the file there. The run of a test has no GPU provider, so Core
/// gives each request its failure.
/// </summary>
public sealed class ScreenshotCommandTests
{
    [Fact]
    public void ScreenshotAsksForAPng()
    {
        List<string> asked = [];
        using CliRun cli = new(gem => gem.Update(_ => (in frame) => Keep(frame, asked)));

        cli.Enter("screenshot");

        Assert.EndsWith(".png", Assert.Single(asked), StringComparison.Ordinal);
    }

    [Fact]
    public void ScreenshotWithTheHdrOptionAsksForAPfm()
    {
        List<string> asked = [];
        using CliRun cli = new(gem => gem.Update(_ => (in frame) => Keep(frame, asked)));

        cli.Enter("screenshot --hdr");

        Assert.EndsWith(".pfm", Assert.Single(asked), StringComparison.Ordinal);
    }

    [Fact]
    public void AScreenshotThatFailedLetsTheNextLineRun()
    {
        using CliRun cli = new();
        cli.Terminal.Enter("screenshot");

        cli.Enter("query stats");

        Assert.Single(cli.Terminal.Results);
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

        Assert.EndsWith(".png", Assert.Single(failed), StringComparison.Ordinal);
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
