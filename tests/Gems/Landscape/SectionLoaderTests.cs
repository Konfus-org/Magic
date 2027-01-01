using System.Numerics;
using Magic.Ecs;
using Magic.Files;
using Magic.Landscape.Resources.Components;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Landscape.Tests;

/// <summary>
/// The section that each terrain entity gets from its position and its size.
/// </summary>
/// <remarks>
/// The hill is the source of the terrain, with one triangle in the sections <c>10/2_3</c> and <c>20/1_1</c>.
/// </remarks>
[Collection<ArchWorlds>]
public sealed class SectionLoaderTests
{
    private const ulong HillId = 3;

    [Fact]
    public void ATerrainEntityGetsTheSectionAtItsPosition()
    {
        using TestRun run = CreateRun();
        Entity ground = CreateGround(run, new AssetHandle<Model>(HillId), size: 10, new Vector3(20, 0, 30));

        run.Update(run.CreateNextFrame());

        Assert.Equal(GetSection(run, "10/2_3"), GetModel(run, ground));
    }

    [Fact]
    public void ATerrainEntityGetsTheSectionOfItsSize()
    {
        using TestRun run = CreateRun();
        Entity ground = CreateGround(run, new AssetHandle<Model>(HillId), size: 20, new Vector3(20, 0, 20));

        run.Update(run.CreateNextFrame());

        Assert.Equal(GetSection(run, "20/1_1"), GetModel(run, ground));
    }

    [Fact]
    public void ATerrainWithNoSizeLogsAnError()
    {
        using TestRun run = CreateRun();
        CreateGround(run, new AssetHandle<Model>(HillId), size: 0, Vector3.Zero);

        run.Update(run.CreateNextFrame());

        Assert.Contains(run.Logged.Errors, static line => line.Contains("has the size 0", StringComparison.Ordinal));
    }

    [Fact]
    public void ATerrainWhoseSourceHasNoTagLogsAnError()
    {
        using TestRun run = CreateRun();
        AssetHandle<Model> plain = run.WriteAsset<Model>("Plain.glb", 4, string.Empty);
        CreateGround(run, plain, size: 10, Vector3.Zero);

        run.Update(run.CreateNextFrame());

        Assert.Contains(run.Logged.Messages, line => line.Contains("has no tag terrain", StringComparison.Ordinal));
    }

    // A run whose project has the hill.
    private static TestRun CreateRun()
    {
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
            gem => gem.Provides(_ => new FixedImporter<Model>(".glb", hill)),
            Registration.Register
        );

        // The tag of the hill makes it a source of sections.
        string file = IFileSystem.Combine(TestRun.ProjectFolder, "Hill.glb");
        run.Files.WriteText(file, string.Empty);
        run.Files.WriteText(
            file + IndexedFile.Sidecar,
            $$"""{ "id": {{HillId}}, "type": "Model", "tags": ["terrain"] }"""
        );
        run.Get<Assets>().Reload([file]);

        return run;
    }

    // A terrain in the world, with no model until it gets its section.
    private static Entity CreateGround(TestRun run, AssetHandle<Model> source, float size, Vector3 position) =>
        run.Get<World>()
            .Entities.Create([
                new Terrain { Source = source, Size = size },
                new Renderer(),
                new Transform { Position = position },
            ]);

    private static AssetHandle<Model> GetSection(TestRun run, string name) =>
        run.Get<Assets>().GetGenerated<Model, Model>(new AssetHandle<Model>(HillId), "terrain", name);

    private static AssetHandle<Model> GetModel(TestRun run, Entity entity) =>
        run.Get<World>().Entities.Get<Renderer>(entity).Model;
}
