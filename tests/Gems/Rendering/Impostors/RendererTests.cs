using System.Linq;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Impostors.Tests;

/// <summary>
/// The impostors of the meshes that many instances draw: a picture of the mesh from 64 sides, baked one mesh in each
/// frame, and a row for each mesh that names its atlases.
/// </summary>
/// <remarks>
/// The world of a test has a mesh for each count of instances that the test gives, each in a batch of its own.
/// </remarks>
public sealed class RendererTests
{
    [Fact]
    public void EachFrameBakesOneMesh()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run, 100, 100);

        MeshProxies? proxies = Render(run, renderer, world);

        Assert.Equal([true, false], GetBaked(run, proxies, 2));
    }

    [Fact]
    public void TheNextFrameBakesTheNextMesh()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run, 100, 100);
        Render(run, renderer, world);

        MeshProxies? proxies = Render(run, renderer, world);

        Assert.Equal([true, true], GetBaked(run, proxies, 2));
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public void AMeshIsBakedFromTheLeastCountOfInstancesOn(int instances, bool isBaked)
    {
        using RenderTestRun run = new();
        Renderer renderer = new(new ImpostorsSettings { MinInstances = 10 }, run.Assets);

        MeshProxies? proxies = Render(run, renderer, CreateWorld(run, instances));

        Assert.Equal([isBaked], GetBaked(run, proxies, 1));
    }

    [Fact]
    public void AMeshThatWaitsForItsOcclusionIsNotBaked()
    {
        using RenderTestRun run = new();
        GpuWorld world = RenderTestRun.SetPendingOcclusion(CreateWorld(run, 100, 100), true, false);

        MeshProxies? proxies = Render(run, Create(run), world);

        Assert.Equal([false, true], GetBaked(run, proxies, 2));
    }

    [Theory]
    [InlineData(BatchPhase.Transparent, false)]
    [InlineData(BatchPhase.Transmissive, false)]
    [InlineData(BatchPhase.Masked, true)]
    public void AMeshThatLightGoesThroughIsNotBaked(BatchPhase phase, bool isBaked)
    {
        using RenderTestRun run = new();
        GpuWorld world = CreateWorld(run, 100) with { Batches = new[] { RenderTestRun.CreateBatch(phase) } };

        MeshProxies? proxies = Render(run, Create(run), world);

        Assert.Equal([isBaked], GetBaked(run, proxies, 1));
    }

    [Fact]
    public void ABakeDrawsTheMeshIntoATileForEachSide()
    {
        using RenderTestRun run = new();

        Render(run, Create(run), CreateWorld(run, 100));

        GpuCommand[] tiles =
        [
            .. Assert
                .Single(run.Api.Passes, static pass => pass.Name == "Bake impostor")
                .Commands.ToArray()
                .Where(static command => command.Kind == GpuCommandKind.SetScissor),
        ];
        Assert.Equal(64, tiles.Select(static tile => (tile.X, tile.Y)).Distinct().Count());
    }

    [Fact]
    public void AMeshWhoseBakeShaderFailedFailsTheFrame()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["BakeImpostorPixel"] = GpuState.Failed;
        RenderFrame frame = run.BeginFrame();

        Create(run).RenderAtlases(frame, run.Graph, CreateWorld(run, 100));

        Assert.Equal([(RenderFailureKind.Shader, "An impostor was not baked")], frame.Failures);
    }

    [Fact]
    public void NoMeshDrawsAsAnImpostorWhileAShaderBuilds()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["EncodeBc4"] = GpuState.Loading;

        MeshProxies? proxies = Render(run, Create(run), CreateWorld(run, 100));

        Assert.Null(proxies);
    }

    [Fact]
    public void AMeshThatLeftLosesItsImpostor()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run, 100, 1);
        Render(run, renderer, world);
        // Another model is now at the index of the mesh, with too few instances for an impostor.
        WorldMesh other = CreateMesh(0) with
        {
            Version = 9,
        };
        GpuWorld changed = world with
        {
            MeshList = new[] { other, CreateMesh(1) },
            MeshUses = new[] { new MeshUse(1, 0, 0, default), new MeshUse(1, 1, 1, default) },
        };

        MeshProxies? proxies = Render(run, renderer, changed);

        Assert.Equal([false, false], GetBaked(run, proxies, 2));
    }

    [Fact]
    public void AMeshIsBakedAgainAfterAFlush()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run, 100);
        Render(run, renderer, world);
        run.Flush();

        Render(run, renderer, world);

        Assert.Contains("Bake impostor", run.Api.Passes.GetNames());
    }

    [Fact]
    public void AMeshThatGotANewVersionIsBakedAgain()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run, 100);
        Render(run, renderer, world);

        // The model loaded again, or the file of a material that draws it changed.
        Render(run, renderer, world with { MeshList = new[] { CreateMesh(0) with { Version = 2 } } });

        Assert.Contains("Bake impostor", run.Api.Passes.GetNames());
    }

    [Fact]
    public void AMeshWaitsForABakeShaderThatBuildsAgain()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["BakeImpostorPixel"] = GpuState.Reloading;

        Render(run, Create(run), CreateWorld(run, 100));

        // The shader that was built before would bake the material as it was, and the mesh keeps its impostor.
        Assert.DoesNotContain("Bake impostor", run.Api.Passes.GetNames());
    }

    [Fact]
    public void AFrameWithNoChangeSendsAndBakesNothing()
    {
        using RenderTestRun run = new();
        Renderer renderer = Create(run);
        GpuWorld world = CreateWorld(run, 100);
        Render(run, renderer, world);

        Render(run, renderer, world);

        Assert.Empty(run.Api.Passes);
    }

    [Fact]
    public void ABakeThatTheUploadRingHasNoRoomForGivesNoImpostors()
    {
        using RenderTestRun run = new();
        run.Api.IsUploadFull = true;

        MeshProxies? proxies = Render(run, Create(run), CreateWorld(run, 100));

        Assert.Null(proxies);
    }

    [Fact]
    public void ThePrepassDrawsTheImpostorsOfTheEarlyAndTheLateList()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(
            RenderTestRun.CreateBatch(BatchPhase.Transparent),
            RenderTestRun.CreateBatch(BatchPhase.Opaque)
        );
        DrawLists draws = run.CreateDraws(world);

        DrawImpostors(run, Create(run), world, draws);

        Assert.Equal(
            [
                draws.GetProxyRange(DrawLists.EarlyList, 1).ArgumentsOffset,
                draws.GetProxyRange(DrawLists.LateList, 1).ArgumentsOffset,
            ],
            run.Api.Passes.Select(static pass => pass.LastCommand.Offset)
        );
    }

    [Fact]
    public void AWorldWithOnlyTransparentBatchesDrawsNoImpostor()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld(RenderTestRun.CreateBatch(BatchPhase.Transparent));

        DrawImpostors(run, Create(run), world, run.CreateDraws(world));

        Assert.Empty(run.Api.Passes);
    }

    private static Renderer Create(RenderTestRun run) => new(new ImpostorsSettings(), run.Assets);

    private static WorldMesh CreateMesh(int index) =>
        new(
            new AssetHandle<Model>(1),
            index,
            FirstIndex: 0,
            IndexCount: 36,
            VertexOffset: 0,
            Version: 1,
            VertexCount: 24,
            ExtraVertexCount: 0,
            ExtraIndexCount: 0,
            LevelCount: 1
        );

    // A world with a mesh for each count of instances.
    private static GpuWorld CreateWorld(RenderTestRun run, params int[] instances) =>
        run.CreateWorld([.. instances.Select(static _ => RenderTestRun.CreateBatch(BatchPhase.Opaque))]) with
        {
            MeshList = instances.Select(static (_, index) => CreateMesh(index)).ToArray(),
            MeshUses = instances.Select(static (count, index) => new MeshUse(count, 0, index, default)).ToArray(),
        };

    private static MeshProxies? Render(RenderTestRun run, Renderer renderer, in GpuWorld world)
    {
        MeshProxies? proxies = renderer.RenderAtlases(run.BeginFrame(), run.Graph, world);
        run.Present();

        return proxies;
    }

    private static void DrawImpostors(RenderTestRun run, Renderer renderer, in GpuWorld world, in DrawLists draws)
    {
        MeshProxies proxies = new(run.CreateBuffer("Texels"), run.CreateBuffer("Table"), default, default);
        renderer.RenderImpostors(
            run.BeginFrame(),
            run.Graph,
            new ImpostorDrawInputs(run.CreateGBuffer(run.CreateView(new(64, 32))), world, draws, proxies)
        );
        run.Present();
    }

    // Whether the row of each mesh names atlases, as the shaders read the rows.
    private static IEnumerable<bool> GetBaked(RenderTestRun run, MeshProxies? proxies, int meshes) =>
        run
            .Api.GetRows<GpuImpostor>(proxies?.Table.Id ?? 0)[..meshes]
            .Select(static row => !row.Albedo.IsNone && !row.Orm.IsNone);
}
