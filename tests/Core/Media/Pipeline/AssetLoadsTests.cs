using System.Collections.Immutable;
using System.Linq;
using Magic.Media.Pipeline;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Media.Pipeline;

/// <summary>
/// What each asked asset depends on: what it is made from, which makes it again, and what it only refers to.
/// </summary>
public sealed class AssetLoadsTests
{
    [Fact]
    public void GetDependenciesGivesWhatAnAssetIsMadeFrom()
    {
        AssetLoads loads = CreateLoads(1, 2).AddMadeFrom(1, 2);

        HashSet<ulong> dependencies = loads.GetDependencies(1);

        Assert.Equal([2UL], dependencies);
    }

    [Fact]
    public void GetDependenciesGivesWhatAnAssetRefersTo()
    {
        AssetLoads loads = CreateLoads(1, 2).AddHandles(1, [2]);

        HashSet<ulong> dependencies = loads.GetDependencies(1);

        Assert.Equal([2UL], dependencies);
    }

    [Fact]
    public void GetDependenciesGivesTheDependenciesOfADependency()
    {
        AssetLoads loads = CreateLoads(1, 2, 3).AddHandles(1, [2]).AddMadeFrom(2, 3);

        HashSet<ulong> dependencies = loads.GetDependencies(1);

        Assert.Contains(3UL, dependencies);
    }

    [Fact]
    public void IsMadeFromIsTrueThroughAnAssetBetween()
    {
        AssetLoads loads = CreateLoads(1, 2, 3).AddMadeFrom(1, 2).AddMadeFrom(2, 3);

        bool isMadeFrom = loads.IsMadeFrom(1, 3);

        Assert.True(isMadeFrom);
    }

    [Fact]
    public void IsMadeFromIsFalseForAnAssetThatIsOnlyReferredTo()
    {
        AssetLoads loads = CreateLoads(1, 2).AddHandles(1, [2]);

        bool isMadeFrom = loads.IsMadeFrom(1, 2);

        Assert.False(isMadeFrom);
    }

    [Fact]
    public void GetMadeFromTheseGivesEachAssetMadeFromAChangedAsset()
    {
        AssetLoads loads = CreateLoads(1, 2, 3).AddMadeFrom(1, 2).AddMadeFrom(2, 3);

        HashSet<ulong> made = loads.GetMadeFromThese([3]);

        Assert.Equal([1UL, 2UL], made.Order());
    }

    [Fact]
    public void GetMadeFromTheseLeavesOutAnAssetThatOnlyRefersToAChangedAsset()
    {
        AssetLoads loads = CreateLoads(1, 2).AddHandles(1, [2]);

        HashSet<ulong> made = loads.GetMadeFromThese([2]);

        Assert.Empty(made);
    }

    // The loads with one loaded entry for each of ids, which depends on nothing.
    private static AssetLoads CreateLoads(params ulong[] ids) =>
        new()
        {
            Entries = ids.ToImmutableDictionary(
                static id => id,
                static _ => new AssetEntry
                {
                    Type = typeof(object),
                    Import = static (_, _, _, _, _) => Task.FromResult(new Made(Result.Failure("not read."), 0)),
                    Stage = AssetStage.Loaded,
                }
            ),
        };
}
