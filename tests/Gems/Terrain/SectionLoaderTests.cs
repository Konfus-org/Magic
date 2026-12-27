using System.Collections.Immutable;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.Terrain.Tests;

/// <summary>
/// The section that each terrain entity of a domain gets as the domain opens.
/// </summary>
public sealed class SectionLoaderTests
{
    private const ulong HillId = 3;

    private const float ChunkSize = 10;

    [Fact]
    public void ATerrainEntityGetsTheSectionOfItsChunk()
    {
        using TestRun run = CreateRun(new Chunk(2, 0, 3, new AssetHandle<Prefab>(Scene.TreeId)));

        Open(run);

        Assert.Equal([GetSection(run, 2, 3)], GetModels(run));
    }

    [Fact]
    public void ATerrainEntityOfADomainThatOpensAgainGetsItsSection()
    {
        using TestRun run = CreateRun(new Chunk(2, 0, 3, new AssetHandle<Prefab>(Scene.TreeId)));
        Open(run);

        Open(run);

        Assert.Equal([GetSection(run, 2, 3)], GetModels(run));
    }

    [Fact]
    public void ATerrainEntityAboveTheGroundChunksGetsNoSection()
    {
        using TestRun run = CreateRun(new Chunk(2, 1, 3, new AssetHandle<Prefab>(Scene.TreeId)));

        Open(run);

        Assert.Equal([AssetHandle<Model>.None], GetModels(run));
    }

    // A run whose yard holds the terrain of the hill in one chunk.
    private static TestRun CreateRun(Chunk chunk)
    {
        Prefab terrain = new()
        {
            Parts =
            [
                new PrefabPart
                {
                    Name = "Ground",
                    Components =
                    [
                        new Transform(),
                        new Renderer(),
                        new Terrain { Source = new AssetHandle<Model>(HillId), Chunks = 1 },
                    ],
                },
            ],
        };
        Domain yard = new() { ChunkSize = ChunkSize, Chunks = [chunk] };
        TestRun run = new(
            Scene.Assets,
            ArchEcs.Registration.Register,
            gem =>
                gem.Provides(_ => new FixedImporter<Prefab>(".prefab", terrain))
                    .Provides(_ => new FixedImporter<Domain>(".domain", yard)),
            Registration.Register
        );

        // The tag of the hill makes it a source of sections. The tests need no triangle of it, so its file is empty.
        string hill = IFileSystem.Combine(TestRun.ProjectFolder, "Hill.glb");
        run.Files.WriteText(hill, string.Empty);
        run.Files.WriteText(hill + ".meta", $$"""{ "id": {{HillId}}, "type": "Model", "tags": ["terrain"] }""");
        run.Get<Assets>().Reload([hill]);

        return run;
    }

    private static void Open(TestRun run)
    {
        Task<Result> open = run.Get<World>()
            .OpenAsync(new AssetHandle<Domain>(Scene.YardId), null, CancellationToken.None);
        run.UpdateUntil(() => open.IsCompleted);
        Assert.True(run.Wait(open).Ok);
    }

    private static AssetHandle<Model> GetSection(TestRun run, int x, int z) =>
        run.Get<Assets>()
            .GetGenerated<Model, Model>(
                new AssetHandle<Model>(HillId),
                Sections.TerrainTag,
                Sections.GetName(ChunkSize, x, z)
            );

    private static ImmutableArray<AssetHandle<Model>> GetModels(TestRun run)
    {
        ImmutableArray<AssetHandle<Model>>.Builder models = ImmutableArray.CreateBuilder<AssetHandle<Model>>();
        foreach (EcsChunk<Terrain, Renderer> chunk in run.Get<World>().Query<Terrain, Renderer>())
        {
            foreach (Renderer renderer in chunk.Second)
            {
                models.Add(renderer.Model);
            }
        }

        return models.ToImmutable();
    }
}
