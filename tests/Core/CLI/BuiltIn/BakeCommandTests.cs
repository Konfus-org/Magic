using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>bake</c> loads assets, so that what their importers make is cached.
/// </summary>
public sealed class BakeCommandTests
{
    [Fact]
    public void BakeImportsEachAssetOfTheRun()
    {
        CountingImporter importer = new();
        using CliRun cli = new(CreateTrees(), gem => gem.Provides(_ => importer));

        cli.Enter("bake");

        Assert.Equal(["Tests/Oak.domain", "Tests/Pine.domain"], importer.Imported.Order());
    }

    [Fact]
    public void BakeWithAPathImportsOnlyTheAssetAtThePath()
    {
        CountingImporter importer = new();
        using CliRun cli = new(CreateTrees(), gem => gem.Provides(_ => importer));

        cli.Enter("bake Tests/Pine.domain");

        Assert.Equal(["Tests/Pine.domain"], importer.Imported);
    }

    [Fact]
    public void BakeWithAFolderImportsTheAssetsUnderTheFolder()
    {
        CountingImporter importer = new();
        using CliRun cli = new(
            [.. CreateTrees(), new TestAsset("Forest/Ash.domain", 3, nameof(Domain))],
            gem => gem.Provides(_ => importer)
        );

        cli.Enter("bake Tests/Forest");

        Assert.Equal(["Tests/Forest/Ash.domain"], importer.Imported);
    }

    [Fact]
    public void BakeOfAPathWithNoAssetFailsWithThePath()
    {
        using CliRun cli = new(CreateTrees(), static gem => gem.Provides(static _ => new CountingImporter()));

        cli.Enter("bake Tests/Desert");

        Assert.Contains("Tests/Desert", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    private static ImmutableArray<TestAsset> CreateTrees() =>
        [new("Oak.domain", 1, nameof(Domain)), new("Pine.domain", 2, nameof(Domain))];

    // Gives an empty domain for each .domain file, and keeps the asset path of each file that it read.
    private sealed class CountingImporter : IAssetImporter<Domain>
    {
        public int Version => 1;

        public ImmutableArray<string> Extensions { get; } = [".domain"];

        public ConcurrentQueue<string> Imported { get; } = [];

        public Task<Result<Domain>> ImportAsync(
            AssetFile file,
            IProgress<LoadProgress>? progress,
            CancellationToken cancel
        )
        {
            Imported.Enqueue(file.Path);

            return Task.FromResult(Result.Success(new Domain { Parts = [] }));
        }
    }
}
