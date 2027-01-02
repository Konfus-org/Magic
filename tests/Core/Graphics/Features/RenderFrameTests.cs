using Magic.Graphics.Features;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.Graphics.Features;

/// <summary>
/// The frame that a render feature gets, and what the feature tells it of a failure.
/// </summary>
public sealed class RenderFrameTests
{
    [Fact]
    public void AFailureIsInTheFrameOneTime()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame();
        frame.Fail(RenderFailureKind.Pass, "The sky was not drawn", "there is no material.");

        frame.Fail(RenderFailureKind.Pass, "The sky was not drawn", "there is no material.");

        Assert.Equal([(RenderFailureKind.Pass, "The sky was not drawn")], frame.Failures);
    }

    [Fact]
    public void AFailureThatStaysIsLoggedOneTime()
    {
        using RenderTestRun run = new();
        run.BeginFrame().Fail(RenderFailureKind.Pass, "The sky was not drawn", "there is no material.");

        run.BeginFrame().Fail(RenderFailureKind.Pass, "The sky was not drawn", "there is no material.");

        Assert.Contains(
            "The sky was not drawn: there is no material",
            Assert.Single(run.Lines),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void AFailureThatComesBackIsLoggedAgain()
    {
        using RenderTestRun run = new();
        run.BeginFrame().Fail(RenderFailureKind.Pass, "The sky was not drawn", "there is no material.");
        run.BeginFrame();

        run.BeginFrame().Fail(RenderFailureKind.Pass, "The sky was not drawn", "it is no sky.");

        Assert.Contains("The sky was not drawn: it is no sky", run.Lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void TheFrameOfAnotherViewIsTheSameFrame()
    {
        using RenderTestRun run = new();
        RenderFrame frame = run.BeginFrame(sec: 2);
        frame.Fail(RenderFailureKind.Pass, "The sky was not drawn", "there is no material.");

        RenderFrame other = frame.ForView(3);

        Assert.Equal((3, 2, frame.Index), (other.View, other.AppSec, other.Index));
        Assert.Equal([(RenderFailureKind.Pass, "The sky was not drawn")], other.Failures);
    }
}
