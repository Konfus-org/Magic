using Magic.DeferredRendering.Culling;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.LevelsOfDetail.Tests;

/// <summary>
/// The rows on the GPU of the levels of each mesh of the world, which come after the model's levels loaded.
/// </summary>
/// <remarks>
/// The world of a test has one mesh: the grid, whose indices start at 100 in the world's.
/// </remarks>
public sealed class RendererTests
{
    private const ulong ModelId = 1;

    private const int FirstIndex = 100;

    [Fact]
    public void TheLevelsOfAMeshFollowItsOwnIndices()
    {
        using RenderTestRun run = CreateRun(Grids.Create(meshes: 1));
        Renderer renderer = run.Get<Renderer>();
        GpuWorld world = CreateWorld(run, CreateMesh(run));
        LevelRange first = Generate(run).Levels[0];

        GpuMeshLevel[] rows = SettleLevels(run, renderer, world);

        Assert.Equal(
            new GpuMeshLevel
            {
                FirstIndex = (uint)(FirstIndex + Grids.Create(meshes: 1).Meshes[0].Indices.Length),
                IndexCount = (uint)first.IndexCount,
                Error = first.Error,
            },
            rows[1]
        );
    }

    [Fact]
    public void Level0IsTheMeshItselfWithItsCountOfLevels()
    {
        using RenderTestRun run = CreateRun(Grids.Create(meshes: 1));
        WorldMesh mesh = CreateMesh(run);

        GpuMeshLevel[] rows = SettleLevels(run, run.Get<Renderer>(), CreateWorld(run, mesh));

        Assert.Equal(
            new GpuMeshLevel
            {
                FirstIndex = FirstIndex,
                IndexCount = (uint)mesh.IndexCount,
                LevelCount = (uint)mesh.LevelCount,
            },
            rows[0]
        );
    }

    [Fact]
    public void AMeshThatLeftLosesItsLevels()
    {
        using RenderTestRun run = CreateRun(Grids.Create(meshes: 1));
        Renderer renderer = run.Get<Renderer>();
        GpuWorld world = CreateWorld(run, CreateMesh(run));
        SettleLevels(run, renderer, world);

        GpuMeshLevel[] rows = Render(
            run,
            renderer,
            world with
            {
                MeshList = new[] { default(WorldMesh) },
                MeshesVersion = 2,
            }
        );

        Assert.Equal(new GpuMeshLevel[GpuWorld.MaxLevels], rows[..GpuWorld.MaxLevels]);
    }

    [Fact]
    public void TheRowsAreSentAgainAfterAFlush()
    {
        using RenderTestRun run = CreateRun(Grids.Create(meshes: 1));
        Renderer renderer = run.Get<Renderer>();
        GpuWorld world = CreateWorld(run, CreateMesh(run));
        GpuMeshLevel[] sent = SettleLevels(run, renderer, world);
        run.Flush();

        GpuMeshLevel[] rows = Render(run, renderer, world);

        Assert.Equal(sent[..GpuWorld.MaxLevels], rows[..GpuWorld.MaxLevels]);
    }

    [Fact]
    public void RowsThatDidNotFitAreSentInTheNextFrame()
    {
        using RenderTestRun run = CreateRun(Grids.Create(meshes: 1));
        Renderer renderer = run.Get<Renderer>();
        GpuWorld world = CreateWorld(run, CreateMesh(run));
        GpuMeshLevel[] sent = SettleLevels(run, renderer, world);
        run.Flush();
        run.Api.IsUploadFull = true;
        renderer.RenderMeshLevels(run.BeginFrame(), run.Graph, world);
        run.Present();
        run.Api.IsUploadFull = false;

        GpuMeshLevel[] rows = Render(run, renderer, world);

        Assert.Equal(sent[..GpuWorld.MaxLevels], rows[..GpuWorld.MaxLevels]);
    }

    [Fact]
    public void AFrameWhoseRowsDidNotFitGivesNoLevels()
    {
        using RenderTestRun run = CreateRun(Grids.Create(meshes: 1));
        run.Api.IsUploadFull = true;

        MeshLevels? levels = run.Get<Renderer>()
            .RenderMeshLevels(run.BeginFrame(), run.Graph, CreateWorld(run, CreateMesh(run)));

        Assert.Null(levels);
    }

    [Fact]
    public void AModelWhoseLevelsWereNotMadeWarnsWithItsName()
    {
        using RenderTestRun run = new(Registration.Register);
        Renderer renderer = run.Get<Renderer>();
        GpuWorld world = CreateWorld(run, CreateMesh(run));

        run.UpdateUntil(() =>
        {
            Render(run, renderer, world);

            return run.Lines.Count > 0;
        });

        Assert.Contains("The levels of detail of model 1 were not made", run.Lines[0], StringComparison.Ordinal);
    }

    // A run whose project has the model, which its importer gives.
    private static RenderTestRun CreateRun(Model model) =>
        new(
            [new TestAsset("Hill.glb", ModelId, nameof(Model))],
            Registration.Register,
            gem => gem.Provides(_ => new FixedImporter<Model>(".glb", model))
        );

    private static ModelLevels Generate(RenderTestRun run) =>
        run.Get<LevelsGenerator>().Generate(Grids.Create(meshes: 1), "Hill.glb", "Hill").Value
        ?? throw new InvalidOperationException("The model has no levels.");

    // The grid as Core places it in the world, with its levels after it.
    private static WorldMesh CreateMesh(RenderTestRun run)
    {
        Mesh mesh = Grids.Create(meshes: 1).Meshes[0];
        (_, int extraIndexCount, int levelCount) = Generate(run).GetMeshLevels(0);

        return new WorldMesh(
            new AssetHandle<Model>(ModelId),
            Index: 0,
            FirstIndex,
            mesh.Indices.Length,
            VertexOffset: 0,
            Version: 1,
            mesh.Vertices.Length,
            ExtraVertexCount: 0,
            extraIndexCount,
            1 + levelCount
        );
    }

    private static GpuWorld CreateWorld(RenderTestRun run, WorldMesh mesh) =>
        run.CreateWorld() with
        {
            MeshList = new[] { mesh },
            MeshesVersion = 1,
        };

    // Runs a frame, and gives the rows of the meshes on the GPU after it.
    private static GpuMeshLevel[] Render(RenderTestRun run, Renderer renderer, in GpuWorld world)
    {
        MeshLevels? levels = renderer.RenderMeshLevels(run.BeginFrame(), run.Graph, world);
        run.Present();

        return run.Api.GetRows<GpuMeshLevel>(levels?.Levels.Id ?? 0);
    }

    // Runs frames until the levels are in the rows, as they load on another thread.
    private static GpuMeshLevel[] SettleLevels(RenderTestRun run, Renderer renderer, GpuWorld world)
    {
        GpuMeshLevel[] rows = [];
        run.UpdateUntil(() =>
        {
            rows = Render(run, renderer, world);

            return rows[0].LevelCount > 0;
        });

        return rows;
    }
}
