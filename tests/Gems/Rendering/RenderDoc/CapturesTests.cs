using Magic.Debugging;
using Magic.Testing;
using Xunit;
using Assert = Xunit.Assert;

namespace Magic.RenderDoc.Tests;

/// <summary>
/// The command <c>render-doc</c> in a run that cannot capture, which says why.
/// </summary>
/// <remarks>
/// The API here has no RenderDoc behind it, so a command that calls it ends the test process.
/// </remarks>
public sealed class CapturesTests
{
    private const StringComparison Ordinal = StringComparison.Ordinal;

    [Fact]
    public void ARunThatRenderDocDidNotStartSaysThatItIsNotAttached()
    {
        using CliRun cli = CreateRun(api: null, hasWindow: true);

        cli.Enter("render-doc");

        Assert.Contains(cli.Run.Logged.Messages, static line => line.Contains("not attached", Ordinal));
    }

    [Fact]
    public void ARunWithNoWindowHasNoFramesToCapture()
    {
        using CliRun cli = CreateRun(CreateApi(), hasWindow: false);

        cli.Enter("render-doc");

        Assert.Contains(cli.Run.Logged.Messages, static line => line.Contains("this run has none", Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ACaptureOfNoFrameIsRefused(int frames)
    {
        using CliRun cli = CreateRun(CreateApi(), hasWindow: true);

        cli.Enter($"render-doc --frames {frames}");

        Assert.Contains(cli.Run.Logged.Messages, static line => line.Contains("give 1 or more frames", Ordinal));
    }

    private static unsafe RenderDocApi CreateApi() => new(null);

    private static CliRun CreateRun(RenderDocApi? api, bool hasWindow) =>
        new(gem =>
            gem.Provides(services => new Captures(
                    api,
                    hasWindow,
                    TestFolders.Create(),
                    new FakeTime(),
                    services.Get<Log>()
                ))
                .Command(static services => services.Get<Captures>().CreateCommand())
        );
}
