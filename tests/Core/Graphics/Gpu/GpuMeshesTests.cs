using System.Numerics;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;
using Magic.Testing;
using Magic.Threading;
using Xunit;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The models on the GPU: a model loads at its first ask, its meshes go into the pools in an update after it loaded,
/// and they leave the pools when no frame asks for the model.
/// </summary>
public sealed class GpuMeshesTests
{
    private const ulong CrateId = 7;

    // The id of no file of the project.
    private const ulong MissingId = 8;

    [Fact]
    public void TheFirstAskGivesAModelThatLoads()
    {
        using TestRun run = CreateRun();
        GpuMeshes meshes = Create(run, new FakeGraphicsApi());

        GpuResource<GpuModel> asked = meshes.Get(new AssetHandle<Model>(CrateId));

        Assert.Equal(GpuState.Loading, asked.State);
    }

    [Fact]
    public void AModelThatWaitsForRoomInTheUploadRingIsPending()
    {
        using TestRun run = CreateRun();
        GpuMeshes meshes = Create(run, new FakeGraphicsApi { IsUploadFull = true });
        meshes.Get(new AssetHandle<Model>(CrateId));

        meshes.Update(At(0), keepSinceSec: 0);

        Assert.Equal(1, meshes.PendingCount);
    }

    [Fact]
    public void AModelThatLoadedIsOnTheGpuAfterTheUpdate()
    {
        using TestRun run = CreateRun();
        GpuMeshes meshes = Create(run, new FakeGraphicsApi());

        GpuResource<GpuModel> crate = Settle(run, meshes, new AssetHandle<Model>(CrateId));

        Assert.Equal(GpuState.Ready, crate.State);
    }

    [Fact]
    public void TheMeshListNamesTheModelOfAMeshOnTheGpu()
    {
        using TestRun run = CreateRun();
        GpuMeshes meshes = Create(run, new FakeGraphicsApi());
        AssetHandle<Model> crate = new(CrateId);
        Settle(run, meshes, crate);

        ReadOnlyMemory<WorldMesh> list = meshes.MeshList;

        Assert.Equal(crate, Assert.Single(list.ToArray()).Model);
    }

    [Fact]
    public void AModelThatDidNotLoadFails()
    {
        using TestRun run = CreateRun();
        GpuMeshes meshes = Create(run, new FakeGraphicsApi());

        GpuResource<GpuModel> missing = Settle(run, meshes, new AssetHandle<Model>(MissingId));

        Assert.Equal(GpuState.Failed, missing.State);
    }

    [Fact]
    public void AModelThatDidNotLoadSaysWhy()
    {
        using TestRun run = CreateRun();
        GpuMeshes meshes = Create(run, new FakeGraphicsApi());
        AssetHandle<Model> missing = new(MissingId);
        Settle(run, meshes, missing);

        string? why = meshes.GetError(missing);

        Assert.NotNull(why);
    }

    [Fact]
    public void TheMeshesOfAModelThatNoFrameAsksForLeaveTheMeshList()
    {
        using TestRun run = CreateRun();
        GpuMeshes meshes = Create(run, new FakeGraphicsApi());
        Settle(run, meshes, new AssetHandle<Model>(CrateId));

        meshes.Update(At(20), keepSinceSec: 10);

        Assert.True(meshes.MeshList.IsEmpty);
    }

    // A run whose project holds the file of the crate: a model of one mesh, a triangle.
    private static TestRun CreateRun() =>
        new(
            [new TestAsset("Crate.mesh", CrateId, nameof(Model))],
            gem =>
                gem.Provides(_ => new FixedImporter<Model>(
                    ".mesh",
                    new Model
                    {
                        Meshes =
                        [
                            new Mesh
                            {
                                Vertices = new Vertex[]
                                {
                                    new() { Position = new Vector3(0, 0, 0) },
                                    new() { Position = new Vector3(2, 4, 6) },
                                    new() { Position = new Vector3(4, 2, 2) },
                                },
                                Indices = new uint[] { 0, 1, 2 },
                            },
                        ],
                    }
                ))
        );

    // The models of the assets of the run, over the GPU in memory.
    private static GpuMeshes Create(TestRun run, FakeGraphicsApi api) =>
        new(run.Get<Assets>(), new Resources(api, run.Get<Threads>(), new RenderGraph(new RenderState())));

    // Asks for the model in each frame until it loads no more, and gives it then. A worker loads the file, so the
    // load has no frame in which it must arrive.
    private static GpuResource<GpuModel> Settle(TestRun run, GpuMeshes meshes, AssetHandle<Model> model)
    {
        GpuResource<GpuModel> asked = default;
        run.UpdateUntil(() =>
        {
            meshes.Update(At(0), keepSinceSec: 0);
            asked = meshes.Get(model);

            return asked.State != GpuState.Loading;
        });

        return asked;
    }

    // The frame of the render thread at the time sec.
    private static RenderFrame At(double sec) =>
        new(
            new Frame
            {
                Index = 0,
                AppSec = sec,
                AppDeltaSec = 0,
                SimSec = sec,
                SimDeltaSec = 0,
            },
            null,
            null,
            new RenderState()
        );
}
