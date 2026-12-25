using Magic.Graphics;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Testing;
using Magic.Threading;
using Xunit;
using ProcessLog = Magic.Debugging.ProcessLog;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The table of what failed to draw: each failure has one row, and row 0 is no failure.
/// </summary>
public sealed class GpuFailuresTests
{
    [Fact]
    public void AFailureDoesNotGetTheRowOfNoFailure()
    {
        GpuFailures failures = Create();

        uint row = failures.Get(FailureKind.Model, "Chair.glb", "The file is not a model.");

        Assert.NotEqual(0u, row);
    }

    [Fact]
    public void TheSameFailureKeepsItsRow()
    {
        GpuFailures failures = Create();
        uint first = failures.Get(FailureKind.Model, "Chair.glb", "The file is not a model.");

        uint again = failures.Get(FailureKind.Model, "Chair.glb", "The file is not a model.");

        Assert.Equal(first, again);
    }

    [Fact]
    public void AnotherFailureGetsAnotherRow()
    {
        GpuFailures failures = Create();
        uint model = failures.Get(FailureKind.Model, "Chair.glb", "The file is not a model.");

        uint texture = failures.Get(FailureKind.Texture, "Chair.glb", "The file is not a texture.");

        Assert.NotEqual(model, texture);
    }

    private static GpuFailures Create() =>
        new(
            new Resources(
                new FakeGraphicsApi(),
                new Threads(ProcessLog.One),
                new RenderGraph(new RenderState(ProcessLog.One), ProcessLog.One),
                ProcessLog.One
            ),
            ProcessLog.One
        );
}
