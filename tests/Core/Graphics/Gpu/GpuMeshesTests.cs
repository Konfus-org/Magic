using System.Numerics;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Testing;
using Magic.Threading;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The models on the GPU, from their first ask until no frame asks for them.
/// </summary>
/// <remarks>
/// A model loads at its first ask. Its meshes go into the pools in an update after it loaded, and they leave the pools
/// when no frame asks for the model.
/// </remarks>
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

        meshes.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.Equal(1, meshes.PendingCount);
    }

    [Fact]
    public void TheIndicesOfAModelThatLoadedAreOnTheGpu()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        RenderGraph graph = CreateGraph(run);
        GpuResources gpu = new(api, run.Get<Threads>(), graph);
        GpuMeshes meshes = new(run.Get<Assets>(), gpu, null, run.Get<Log>());
        Settle(run, meshes, new AssetHandle<Model>(CrateId));

        gpu.Present(graph.Finish());

        Assert.Equal([2, 0, 1], api.GetRows<uint>(meshes.Indices.Id)[..3]);
    }

    [Fact]
    public void ThePositionsOfAModelThatLoadedAreOnTheGpuAsStepsFromTheCenterOfTheMesh()
    {
        FakeGraphicsApi api = new();
        using TestRun run = CreateRun();
        RenderGraph graph = CreateGraph(run);
        GpuResources gpu = new(api, run.Get<Threads>(), graph);
        GpuMeshes meshes = new(run.Get<Assets>(), gpu, null, run.Get<Log>());
        Settle(run, meshes, new AssetHandle<Model>(CrateId));

        gpu.Present(graph.Finish());

        // The box of the crate is 4 x 4 x 6 around (2, 2, 3), so its steps are 1 / 8192.
        Assert.Equal(
            [new Vector3(0, 0, 0), new Vector3(2, 4, 6), new Vector3(4, 2, 2)],
            [Unpack(0), Unpack(1), Unpack(2)]
        );
        Vector3 Unpack(int vertex)
        {
            ReadOnlySpan<ushort> counts = api.GetRows<ushort>(meshes.Vertices.Id).AsSpan(vertex * 12, 3);

            return new Vector3(2, 2, 3) + ((new Vector3(counts[0], counts[1], counts[2]) - new Vector3(32_768)) / 8192);
        }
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

        Assert.Contains($"{MissingId}", why, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMeshesOfAModelThatNoFrameAsksForLeaveTheMeshList()
    {
        using TestRun run = CreateRun();
        GpuMeshes meshes = Create(run, new FakeGraphicsApi());
        Settle(run, meshes, new AssetHandle<Model>(CrateId));

        meshes.Update(TestGpu.CreateFrame(20), keepSinceSec: 10);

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
                                Indices = new uint[] { 2, 0, 1 },
                            },
                        ],
                    }
                ))
        );

    // The models of the assets of the run, over the GPU in memory.
    private static GpuMeshes Create(TestRun run, FakeGraphicsApi api) =>
        new(run.Get<Assets>(), new GpuResources(api, run.Get<Threads>(), CreateGraph(run)), null, run.Get<Log>());

    private static RenderGraph CreateGraph(TestRun run)
    {
        Log log = run.Get<Log>();

        return new RenderGraph(new RenderState(log), log);
    }

    // Asks for the model in each frame until it loads no more, and gives it then. A worker loads the file, so the
    // load has no frame in which it must arrive.
    private static GpuResource<GpuModel> Settle(TestRun run, GpuMeshes meshes, AssetHandle<Model> model)
    {
        GpuResource<GpuModel> asked = default;
        run.UpdateUntil(() =>
        {
            meshes.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);
            asked = meshes.Get(model);

            return asked.State != GpuState.Loading;
        });

        return asked;
    }
}
