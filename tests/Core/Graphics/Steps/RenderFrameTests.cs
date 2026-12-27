using Magic.Graphics.Steps;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.Graphics.Steps;

/// <summary>
/// The frame that a render step gets, and what the step tells it of a failure.
/// </summary>
public sealed class RenderFrameTests
{
    [Fact]
    public void AFailureIsInTheFrameOneTime()
    {
        using StepRun run = new();
        RenderFrame frame = run.BeginFrame();
        frame.Fail(RenderFailureKind.Pass, "The sky was not drawn", "there is no material.");

        frame.Fail(RenderFailureKind.Pass, "The sky was not drawn", "there is no material.");

        Assert.Equal([(RenderFailureKind.Pass, "The sky was not drawn")], frame.Failures);
    }

    [Fact]
    public void AFailureThatStaysIsLoggedOneTime()
    {
        using StepRun run = new();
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
        using StepRun run = new();
        run.BeginFrame().Fail(RenderFailureKind.Pass, "The sky was not drawn", "there is no material.");
        run.BeginFrame();

        run.BeginFrame().Fail(RenderFailureKind.Pass, "The sky was not drawn", "it is no sky.");

        Assert.Contains("The sky was not drawn: it is no sky", run.Lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void TheFrameOfAnotherViewIsTheSameFrame()
    {
        using StepRun run = new();
        RenderFrame frame = run.BeginFrame(sec: 2);
        frame.Fail(RenderFailureKind.Pass, "The sky was not drawn", "there is no material.");

        RenderFrame other = frame.ForView(3);

        Assert.Equal((3, 2, frame.Index), (other.View, other.AppSec, other.Index));
        Assert.Equal([(RenderFailureKind.Pass, "The sky was not drawn")], other.Failures);
    }
}
