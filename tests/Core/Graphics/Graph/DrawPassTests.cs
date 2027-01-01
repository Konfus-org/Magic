using System.Drawing;
using System.Linq;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.Graphics.Graph;

/// <summary>
/// What a gem says of a draw pass, as the provider gets it.
/// </summary>
public sealed class DrawPassTests
{
    private static readonly DrawShaders _shaders = new(
        TestGpu.CreateEntry("Paint", ShaderStage.Vertex),
        TestGpu.CreateEntry("Paint", ShaderStage.Pixel)
    );

    private static readonly GpuRenderTargets _noTargets = new();

    private static readonly GpuConstants _constants = new(1);

    [Fact]
    public void APassUsesItsTargets()
    {
        using RenderTestRun run = new();
        GpuTexture color = run.CreateTexture("Color", new(64, 32));
        GpuTexture depth = run.CreateTexture("Depth", new(64, 32));
        GpuRenderTargets targets = new()
        {
            Colors = [new GpuTarget { Texture = color }],
            Depth = new GpuTarget { Texture = depth },
        };

        Begin(run, targets).DrawTriangle(new Rectangle(0, 0, 64, 32));

        GpuPass pass = Assert.Single(run.Present());
        Assert.True(pass.Has(color, GpuAccess.ColorTarget));
        Assert.True(pass.Has(depth, GpuAccess.DepthTarget));
    }

    [Fact]
    public void ATriangleIsClippedToItsPart()
    {
        using RenderTestRun run = new();

        Begin(run).DrawTriangle(new Rectangle(4, 8, 16, 32));

        GpuCommand scissor = Assert.Single(run.Present().GetCommands(GpuCommandKind.SetScissor));
        Assert.Equal((4u, 8u, 16u, 32u), (scissor.X, scissor.Y, scissor.Z, scissor.W));
    }

    [Theory]
    [InlineData(0, 32)]
    [InlineData(16, -1)]
    public void ATriangleClippedToNoPixelIsNotDrawn(int width, int height)
    {
        using RenderTestRun run = new();

        Begin(run).DrawTriangle(new Rectangle(0, 0, width, height));

        Assert.Empty(run.Present().GetCommands(GpuCommandKind.Draw));
    }

    [Fact]
    public void EachIndexedDrawHasItsRangeOfTheIndices()
    {
        using RenderTestRun run = new();
        GpuBuffer indices = run.CreateBuffer("Indices");

        Begin(run).DrawIndexed(indices, [CreateDraw(first: 0, width: 8), CreateDraw(first: 6, width: 8)]);

        IReadOnlyList<GpuPass> passes = run.Present();
        Assert.True(Assert.Single(passes).Has(indices, GpuAccess.Index));
        Assert.Equal(
            [(6u, 0u), (6u, 6u)],
            passes.GetCommands(GpuCommandKind.DrawIndexed).Select(static draw => (draw.X, draw.Z))
        );
    }

    [Fact]
    public void AnIndexedDrawClippedToNoPixelIsLeftOut()
    {
        using RenderTestRun run = new();
        GpuBuffer indices = run.CreateBuffer("Indices");

        Begin(run).DrawIndexed(indices, [CreateDraw(first: 0, width: 0), CreateDraw(first: 6, width: 8)]);

        Assert.Equal(6u, Assert.Single(run.Present().GetCommands(GpuCommandKind.DrawIndexed)).Z);
    }

    [Fact]
    public void AnIndirectDrawUsesTheArgumentsAndTheCount()
    {
        using RenderTestRun run = new();
        GpuBuffer arguments = run.CreateBuffer("Arguments");
        GpuBuffer count = run.CreateBuffer("Count");

        Begin(run).DrawIndirectCount(arguments, count, [new IndirectRange(32, 8, 5)]);

        GpuPass pass = Assert.Single(run.Present());
        Assert.True(pass.Has(arguments, GpuAccess.Indirect));
        Assert.True(pass.Has(count, GpuAccess.Indirect));
        Assert.Equal(
            (arguments.Id, 32ul, count.Id, 8ul, 5u),
            (
                pass.LastCommand.Id,
                pass.LastCommand.Offset,
                pass.LastCommand.Id2,
                pass.LastCommand.Offset2,
                pass.LastCommand.X
            )
        );
    }

    [Fact]
    public void AnIndexedIndirectDrawBindsTheIndicesOneTime()
    {
        using RenderTestRun run = new();
        GpuBuffer indices = run.CreateBuffer("Indices");
        GpuBuffer arguments = run.CreateBuffer("Arguments");

        Begin(run)
            .DrawIndexedIndirectCount(
                indices,
                arguments,
                arguments,
                [new IndirectRange(0, 64, 1), new IndirectRange(20, 68, 2)]
            );

        IReadOnlyList<GpuPass> passes = run.Present();
        Assert.Equal(indices.Id, Assert.Single(passes.GetCommands(GpuCommandKind.BindIndexBuffer)).Id);
        Assert.Equal(
            [0ul, 20ul],
            passes.GetCommands(GpuCommandKind.DrawIndexedIndirectCount).Select(static draw => draw.Offset)
        );
    }

    private static IndexedDraw CreateDraw(uint first, int width) =>
        new()
        {
            IndexCount = 6,
            FirstIndex = first,
            Scissor = new Rectangle(0, 0, width, 8),
            Constants = new GpuConstants(first),
        };

    private static DrawPass Begin(RenderTestRun run) => Begin(run, _noTargets);

    private static DrawPass Begin(RenderTestRun run, in GpuRenderTargets targets) =>
        run.Graph.Draw("Paint", _shaders, targets, _constants, RenderStage.Output);
}
