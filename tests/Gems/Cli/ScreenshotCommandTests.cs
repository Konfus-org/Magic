using Magic.Events;
using Magic.Projects;
using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// <c>screenshot</c> asks the renderer for a picture of the next frame.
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

    // Keeps the path of each screenshot that the frame asks for.
    private static void Keep(in Frame frame, List<string> asked)
    {
        foreach (ScreenshotRequested request in frame.Events.Get<ScreenshotRequested>())
        {
            asked.Add(request.Path);
        }
    }
}
