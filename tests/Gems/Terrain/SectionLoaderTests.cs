using System.Collections.Immutable;
using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Terrain.Tests;

/// <summary>
/// The section that each terrain entity of a domain gets as the domain arrives.
/// </summary>
/// <remarks>
/// Each test has a run with a yard whose one chunk places the prefab of the terrain. The hill is the source of the
/// terrain, with one triangle in the sections <c>10/2_3</c> and <c>20/1_1</c>.
/// </remarks>
[Collection<ArchWorlds>]
public sealed class SectionLoaderTests
{
    private const ulong HillId = 3;

    [Fact]
    public void ATerrainEntityGetsTheSectionOfItsChunk()
    {
        using TestRun run = CreateRun(2, 0, 3);
        Entity ground = CreateGround(run, chunks: 1);
        Read(run, GetPlaced(chunks: 1));

        Arrive(run);

        Assert.Equal(GetSection(run, "10/2_3"), GetModel(run, ground));
    }

    [Fact]
    public void ATerrainOverSeveralChunksGetsTheSectionThatSpansThem()
    {
        using TestRun run = CreateRun(2, 0, 2);
        Entity ground = CreateGround(run, chunks: 2);
        Read(run, GetPlaced(chunks: 2));

        Arrive(run);

        Assert.Equal(GetSection(run, "20/1_1"), GetModel(run, ground));
    }

    [Fact]
    public void ATerrainEntityOfADomainThatIsReadAgainGetsItsSection()
    {
        using TestRun run = CreateRun(2, 0, 3);
        Read(run, GetPlaced(chunks: 1));
        Read(run, GetPlaced(chunks: 1));
        Entity ground = CreateGround(run, chunks: 1);

        Arrive(run);

        Assert.Equal(GetSection(run, "10/2_3"), GetModel(run, ground));
    }

    [Fact]
    public void TheSectionsOfADomainThatLeftAreDropped()
    {
        using TestRun run = CreateRun(2, 0, 3);
        Entity ground = CreateGround(run, chunks: 1);
        Read(run, GetPlaced(chunks: 1));
        Read(run);

        Arrive(run);

        Assert.Equal(new AssetHandle<Model>(HillId), GetModel(run, ground));
    }

    [Theory]
    [InlineData(2, 1, 3, 1)]
    [InlineData(3, 0, 2, 2)]
    [InlineData(2, 0, 3, 2)]
    [InlineData(2, 0, 3, 0)]
    public void ATerrainInAChunkThatIsNoCornerOfASectionLogsAnError(int x, int y, int z, int chunks)
    {
        using TestRun run = CreateRun(x, y, z);
        Lines lines = new();
        using Subscription sink = run.Get<Log>().Register(lines);

        Read(run, GetPlaced(chunks));

        Assert.Contains(lines.Messages, line => line.Contains($"spans {chunks} chunks", StringComparison.Ordinal));
    }

    [Fact]
    public void ATerrainWhosePrefabIsInNoChunkLogsAnError()
    {
        using TestRun run = CreateRun(2, 0, 3);
        Lines lines = new();
        using Subscription sink = run.Get<Log>().Register(lines);

        Read(
            run,
            [
                new Terrain { Source = new AssetHandle<Model>(HillId), Chunks = 1 },
                new Owner { Domain = new AssetHandle<Domain>(Scene.YardId), Prefab = new AssetHandle<Prefab>(99) },
            ]
        );

        Assert.Contains(lines.Messages, line => line.Contains("is in no chunk", StringComparison.Ordinal));
    }

    [Fact]
    public void ATerrainWhoseSourceHasNoTagLogsAnError()
    {
        using TestRun run = CreateRun(2, 0, 3);
        AssetHandle<Model> plain = run.WriteAsset<Model>("Plain.glb", 4, string.Empty);
        Lines lines = new();
        using Subscription sink = run.Get<Log>().Register(lines);

        Read(run, [new Terrain { Source = plain, Chunks = 1 }, CreateOwner()]);

        Assert.Contains(lines.Messages, line => line.Contains("has no tag terrain", StringComparison.Ordinal));
    }

    [Fact]
    public void ASectionThatDoesNotLoadLogsAnError()
    {
        using TestRun run = CreateRun(7, 0, 7);
        CreateGround(run, chunks: 1);
        Read(run, GetPlaced(chunks: 1));
        Lines lines = new();
        using Subscription sink = run.Get<Log>().Register(lines);

        Arrive(run);

        Assert.Contains(lines.Messages, line => line.Contains("did not load", StringComparison.Ordinal));
    }

    // A run whose yard places the prefab of the terrain in the chunk at x, y, z.
    private static TestRun CreateRun(int x, int y, int z)
    {
        Domain yard = new() { ChunkSize = 10, Chunks = [new Chunk(x, y, z, new AssetHandle<Prefab>(Scene.TreeId))] };
        Model hill = new()
        {
            Meshes =
            [
                new Mesh
                {
                    Vertices = new[]
                    {
                        new Vertex { Position = new Vector3(22, 0, 31) },
                        new Vertex { Position = new Vector3(22, 0, 34) },
                        new Vertex { Position = new Vector3(25, 0, 31) },
                    },
                    Indices = new uint[] { 0, 1, 2 },
                },
            ],
        };
        TestRun run = new(
            Scene.Assets,
            ArchEcs.Registration.Register,
            gem =>
                gem.Provides(_ => new FixedImporter<Domain>(".domain", yard))
                    .Provides(_ => new FixedImporter<Model>(".glb", hill)),
            Registration.Register
        );

        // The tag of the hill makes it a source of sections.
        string file = IFileSystem.Combine(TestRun.ProjectFolder, "Hill.glb");
        run.Files.WriteText(file, string.Empty);
        run.Files.WriteText(file + ".meta", $$"""{ "id": {{HillId}}, "type": "Model", "tags": ["terrain"] }""");
        run.Get<Assets>().Reload([file]);

        return run;
    }

    // The components that the read of the yard gives for its terrain.
    private static ImmutableArray<IComponent> GetPlaced(int chunks) =>
        [new Terrain { Source = new AssetHandle<Model>(HillId), Chunks = chunks }, CreateOwner()];

    private static Owner CreateOwner() =>
        new() { Domain = new AssetHandle<Domain>(Scene.YardId), Prefab = new AssetHandle<Prefab>(Scene.TreeId) };

    // The terrain of the yard in the world. It draws the whole hill until it gets its section.
    private static Entity CreateGround(TestRun run, int chunks) =>
        run.Get<World>().Create([.. GetPlaced(chunks), new Renderer { Model = new AssetHandle<Model>(HillId) }]);

    private static void Read(TestRun run, params ImmutableArray<ImmutableArray<IComponent>> entities) =>
        Wait(run, run.Get<SectionLoader>().OnDomainReadAsync(entities, CancellationToken.None));

    private static void Arrive(TestRun run) =>
        Wait(run, run.Get<SectionLoader>().OnDomainArrivedAsync(CancellationToken.None));

    private static void Wait(TestRun run, Task task) =>
        run.Wait(
            task.ContinueWith(
                static ended =>
                    ended.IsCompletedSuccessfully
                        ? true
                        : throw new InvalidOperationException("The hook failed.", ended.Exception),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            )
        );

    private static AssetHandle<Model> GetSection(TestRun run, string name) =>
        run.Get<Assets>().GetGenerated<Model, Model>(new AssetHandle<Model>(HillId), "terrain", name);

    private static AssetHandle<Model> GetModel(TestRun run, Entity entity) =>
        run.Get<World>().Get<Renderer>(entity).Model;
}
