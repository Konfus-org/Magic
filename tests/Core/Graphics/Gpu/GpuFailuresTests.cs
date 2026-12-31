using Magic.Graphics;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Testing;
using Xunit;
using Log = Magic.Debugging.Log;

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

        uint row = failures.Get(AssetFailureKind.Model, "Chair.glb", "The file is not a model.");

        Assert.NotEqual(0u, row);
    }

    [Fact]
    public void TheSameFailureKeepsItsRow()
    {
        GpuFailures failures = Create();
        uint first = failures.Get(AssetFailureKind.Model, "Chair.glb", "The file is not a model.");

        uint again = failures.Get(AssetFailureKind.Model, "Chair.glb", "The file is not a model.");

        Assert.Equal(first, again);
    }

    [Fact]
    public void AnotherFailureGetsAnotherRow()
    {
        GpuFailures failures = Create();
        uint model = failures.Get(AssetFailureKind.Model, "Chair.glb", "The file is not a model.");

        uint texture = failures.Get(AssetFailureKind.Texture, "Chair.glb", "The file is not a texture.");

        Assert.NotEqual(model, texture);
    }

    private static GpuFailures Create()
    {
        RenderGraph graph = TestGpu.CreateGraph(new FakeGraphicsApi());

        return new(Assert.IsType<GpuResources>(graph.Gpu), graph, new Log(new FakeTime()));
    }
}
