using System.Linq;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Shaders;
using Magic.Graphics.Worlds;
using Magic.Testing;
using Xunit;

namespace Magic.DeferredRendering.Tests;

/// <summary>
/// The draws of what casts shadows into the depth texture of a view of a light.
/// </summary>
/// <remarks>
/// The first pass clears the texture and each pass after it keeps what is there. A texture with no caster is cleared
/// too, so that it shows no shadow.
/// </remarks>
public sealed class CasterDepthTests
{
    private const int List = DrawLists.FirstCasterList;

    [Fact]
    public void ABatchThatCastsNoShadowIsNoCaster()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque) with { CastsShadows = false });

        bool hasCasters = CasterDepth.HasCasters(world);

        Assert.False(hasCasters);
    }

    [Fact]
    public void OneBatchThatCastsShadowsIsACaster()
    {
        using RenderTestRun run = new();
        DrawBatch batch = RenderTestRun.CreateBatch(BatchPhase.Opaque);
        GpuWorld world = run.CreateWorld(batch with { CastsShadows = false }, batch);

        bool hasCasters = CasterDepth.HasCasters(world);

        Assert.True(hasCasters);
    }

    [Fact]
    public void OnlyTheFirstDrawClearsTheTarget()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(
            RenderTestRun.CreateBatch(BatchPhase.Opaque),
            RenderTestRun.CreateBatch(BatchPhase.Masked)
        );

        IReadOnlyList<GpuPass> passes = Draw(run, world, run.CreateDraws(world));

        Assert.Equal([TargetLoad.Clear, TargetLoad.Keep], GetLoads(passes));
    }

    [Fact]
    public void ATargetThatIsClearKeepsWhatItHolds()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque));

        IReadOnlyList<GpuPass> passes = Draw(run, world, run.CreateDraws(world), isTargetCleared: true);

        Assert.Equal([TargetLoad.Keep], GetLoads(passes));
    }

    [Fact]
    public void ATargetWithNoCasterIsClearedWithNoDraw()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque) with { CastsShadows = false });

        IReadOnlyList<GpuPass> passes = Draw(run, world, run.CreateDraws(world));

        GpuPass clear = Assert.Single(passes);
        Assert.Equal(TargetLoad.Clear, clear.Targets.Depth?.Load);
        Assert.DoesNotContain(clear.Commands.ToArray(), static command => command.Kind == GpuCommandKind.Draw);
    }

    [Fact]
    public void TheProxiesAreDrawnFromTheirOwnArguments()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque));
        DrawLists draws = run.CreateDraws(world) with { Proxies = CreateProxies(run) };

        IReadOnlyList<GpuPass> passes = Draw(run, world, draws);

        GpuPass proxies = Assert.Single(passes, static pass => pass.Name == "Draw shadow map proxies");
        Assert.Equal(draws.ProxyArguments.Id, proxies.LastCommand.Id);
    }

    [Fact]
    public void TheProxiesDrawTheBatchesThatOccludeAndCastShadows()
    {
        using RenderTestRun run = new();
        DrawBatch opaque = RenderTestRun.CreateBatch(BatchPhase.Opaque);
        GpuWorld world = run.CreateWorld(
            opaque with
            {
                CastsShadows = false,
            },
            opaque,
            RenderTestRun.CreateBatch(BatchPhase.Transparent),
            RenderTestRun.CreateBatch(BatchPhase.Masked)
        );
        DrawLists draws = run.CreateDraws(world) with { Proxies = CreateProxies(run) };

        IReadOnlyList<GpuPass> passes = Draw(run, world, draws);

        GpuPass proxies = Assert.Single(passes, static pass => pass.Name == "Draw shadow map proxies");
        Assert.Equal(
            [draws.GetProxyRange(List, 1).ArgumentsOffset, draws.GetProxyRange(List, 3).ArgumentsOffset],
            proxies
                .Commands.ToArray()
                .Where(static command => command.Kind == GpuCommandKind.DrawIndirectCount)
                .Select(static command => command.Offset)
        );
    }

    [Fact]
    public void ABatchWhoseShaderFailedLeavesTheOtherBatchesDrawn()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["DrawMaskedDepthPixel"] = GpuState.Failed;
        GpuWorld world = run.CreateWorld(
            RenderTestRun.CreateBatch(BatchPhase.Masked),
            RenderTestRun.CreateBatch(BatchPhase.Opaque)
        );

        IReadOnlyList<GpuPass> passes = Draw(run, world, run.CreateDraws(world));

        Assert.Equal(["Draw shadow map"], passes.GetNames());
    }

    [Fact]
    public void ABatchWhoseShaderFailedFailsTheFrame()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["DrawMaskedDepthPixel"] = GpuState.Failed;
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Masked));
        RenderFrame frame = run.BeginFrame();

        new CasterDepth(run.Assets).FindFailedShaders(frame, run.Graph, world, run.CreateDraws(world));

        Assert.Equal([(RenderFailureKind.Shader, "A shadow was not drawn")], frame.Failures);
    }

    [Fact]
    public void ProxiesWhoseShaderFailedAreNotDrawn()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["DrawProxyPixel"] = GpuState.Failed;
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Opaque));
        DrawLists draws = run.CreateDraws(world) with { Proxies = CreateProxies(run) };

        IReadOnlyList<GpuPass> passes = Draw(run, world, draws);

        Assert.Equal(["Draw shadow map"], passes.GetNames());
    }

    private static IReadOnlyList<GpuPass> Draw(
        RenderTestRun run,
        in GpuWorld world,
        in DrawLists draws,
        bool isTargetCleared = false
    )
    {
        CasterDepth depth = new(run.Assets);
        depth.FindFailedShaders(run.BeginFrame(), run.Graph, world, draws);
        depth.Draw(
            run.Graph,
            world,
            draws,
            List,
            run.CreateTexture("Map", new(16, 16)),
            run.CreateBuffer("Draw constants"),
            run.CreateBuffer("View of the light"),
            isDepthClamped: false,
            isTargetCleared
        );

        return run.Present();
    }

    private static IEnumerable<TargetLoad?> GetLoads(IEnumerable<GpuPass> passes) =>
        passes.Select(static pass => pass.Targets.Depth?.Load);

    private static MeshProxies CreateProxies(RenderTestRun run) =>
        new(
            run.CreateBuffer("Texels"),
            run.CreateBuffer("Table"),
            ShaderEntry.Create(run.Assets, "Proxy", "DrawProxyVertex", ShaderStage.Vertex),
            ShaderEntry.Create(run.Assets, "Proxy", "DrawProxyPixel", ShaderStage.Pixel)
        );
}
