using System.Linq;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.DomainImporter.Tests;

/// <summary>
/// A <c>.domain</c> file as a domain: its settings, and the prefabs in its folder with their places.
/// </summary>
public sealed class ImporterTests
{
    [Fact]
    public void AChunkFileIsTheChunkThatItsNameSays()
    {
        using TestRun run = new(Registration.Register);
        AssetHandle<Prefab> chunk = run.WriteAsset<Prefab>("Yard/2_0_-3.chunk", 5, string.Empty);

        Result<Domain> domain = Load(run, "{}");

        Assert.Equal([new Chunk(2, 0, -3, chunk)], domain.Value?.Chunks ?? []);
    }

    [Fact]
    public void AGlobalFileIsAPrefabAtTheOriginOfTheDomain()
    {
        using TestRun run = new(Registration.Register);
        AssetHandle<Prefab> sky = run.WriteAsset<Prefab>("Yard/Sky.global", 5, string.Empty);

        Result<Domain> domain = Load(run, "{}");

        Assert.Equal([sky], domain.Value?.Globals ?? []);
    }

    [Theory]
    [InlineData("Yard/Tree.prefab")]
    [InlineData("Forest/0_0_0.chunk")]
    public void APrefabThatIsNoPartOfTheDomainIsLeftOut(string file)
    {
        using TestRun run = new(Registration.Register);
        run.WriteAsset<Prefab>(file, 5, string.Empty);
        AssetHandle<Prefab> chunk = run.WriteAsset<Prefab>("Yard/1_0_0.chunk", 6, string.Empty);

        Result<Domain> domain = Load(run, "{}");

        Assert.Equal([chunk], (domain.Value?.Chunks ?? []).Select(static held => held.Prefab));
    }

    [Theory]
    [InlineData("1_2")]
    [InlineData("1_2_3_4")]
    [InlineData("1_2_north")]
    public void AChunkFileWhoseNameIsNoPlaceFailsTheDomainByItsName(string name)
    {
        using TestRun run = new(Registration.Register);
        run.WriteAsset<Prefab>($"Yard/{name}.chunk", 5, string.Empty);

        Result<Domain> domain = Load(run, "{}");

        Assert.Contains($"{name}.chunk is not named x_y_z", domain.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFileSetsTheSizeOfTheChunks()
    {
        using TestRun run = new(Registration.Register);

        Result<Domain> domain = Load(run, """{ "chunkSize": 32 }""");

        Assert.Equal(32, domain.Value?.ChunkSize);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-8")]
    [InlineData("\"Infinity\"")]
    [InlineData("\"NaN\"")]
    public void AChunkSizeThatIsNotAboveZeroFails(string size)
    {
        using TestRun run = new(Registration.Register);

        Result<Domain> domain = Load(run, $$"""{ "chunkSize": {{size}} }""");

        Assert.Contains("not a size above 0", domain.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileThatIsNoJsonFails()
    {
        using TestRun run = new(Registration.Register);

        Result<Domain> domain = Load(run, "{ \"chunkSize\": ");

        Assert.Contains("$.chunkSize", domain.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ANewChunkFileInTheFolderComesWithTheNextLoad()
    {
        using TestRun run = new(Registration.Register);
        AssetHandle<Domain> yard = run.WriteAsset<Domain>("Yard/Yard.domain", 1, "{}");
        run.Wait(run.Get<Assets>().LoadAsync(yard, null, CancellationToken.None));
        AssetHandle<Prefab> chunk = run.WriteAsset<Prefab>("Yard/1_0_0.chunk", 5, string.Empty);

        Result<Domain> domain = run.Wait(run.Get<Assets>().LoadAsync(yard, null, CancellationToken.None));

        Assert.Equal([new Chunk(1, 0, 0, chunk)], domain.Value?.Chunks ?? []);
    }

    private static Result<Domain> Load(TestRun run, string text)
    {
        AssetHandle<Domain> yard = run.WriteAsset<Domain>("Yard/Yard.domain", 1, text);

        return run.Wait(run.Get<Assets>().LoadAsync(yard, null, CancellationToken.None));
    }
}
