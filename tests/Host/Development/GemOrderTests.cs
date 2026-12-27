using System.Collections.Immutable;
using System.Linq;
using Magic.Development;
using Magic.Gem;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Host.Tests.Development;

/// <summary>
/// Which gems a run starts, and in what order.
/// </summary>
/// <remarks>
/// Each test gives the gems that can be found as a shelf in memory, so no code is loaded.
/// </remarks>
public sealed class GemOrderTests
{
    [Fact]
    public void GemsThatNeedNoOtherKeepTheOrderOfTheProject()
    {
        Shelf shelf = new(CreateGem("Rain"), CreateGem("Fog"));

        IEnumerable<string> order = shelf.Resolve(["Rain", "Fog"]);

        Assert.Equal(["Rain", "Fog"], order);
    }

    [Fact]
    public void AGemComesAfterTheGemThatItNeeds()
    {
        Shelf shelf = new(CreateGem("Rain", "Sky"), CreateGem("Sky"));

        IEnumerable<string> order = shelf.Resolve(["Rain", "Sky"]);

        Assert.Equal(["Sky", "Rain"], order);
    }

    [Fact]
    public void AGemThatAnotherNeedsLoadsWhenTheProjectDoesNotListIt()
    {
        Shelf shelf = new(CreateGem("Rain", "Clouds"), CreateGem("Clouds", "Sky"), CreateGem("Sky"));

        IEnumerable<string> order = shelf.Resolve(["Rain"]);

        Assert.Equal(["Sky", "Clouds", "Rain"], order);
    }

    [Fact]
    public void TheCodeOfTheProjectComesAfterTheListedGems()
    {
        Shelf shelf = new(CreateGem("Rain"), CreateGem("Garden"));

        IEnumerable<string> order = shelf.Resolve(["Rain"], project: "Garden");

        Assert.Equal(["Rain", "Garden"], order);
    }

    [Theory]
    [InlineData("Rain", "Rain")]
    [InlineData("Rain", "rain")]
    [InlineData("Rain", "Rain@1.2")]
    public void AGemThatIsListedTwiceStartsOnce(string first, string second)
    {
        Shelf shelf = new(CreateGem("Rain"));

        IEnumerable<string> order = shelf.Resolve([first, second]);

        Assert.Equal(["Rain"], order);
    }

    [Fact]
    public void AGemThatIsListedTwiceIsAnErrorWithItsName()
    {
        Shelf shelf = new(CreateGem("Rain"));

        shelf.Resolve(["Rain", "Rain"]);

        Assert.Contains("Rain", Assert.Single(shelf.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void AGemThatIsNotFoundLeavesTheOthers()
    {
        Shelf shelf = new(CreateGem("Rain"));

        IEnumerable<string> order = shelf.Resolve(["Snow", "Rain"]);

        Assert.Equal(["Rain"], order);
    }

    [Fact]
    public void AGemThatIsNotFoundIsAnErrorWithItsNameAndTheReason()
    {
        Shelf shelf = new();

        shelf.Resolve(["Snow"]);

        Assert.Matches("Snow.*no code", Assert.Single(shelf.Errors));
    }

    [Fact]
    public void AGemWhoseCodeDoesNotLoadLeavesTheOthers()
    {
        Shelf shelf = new(CreateGem("Rain"), CreateGem("Snow")) { Broken = "Snow" };

        IEnumerable<string> order = shelf.Resolve(["Snow", "Rain"]);

        Assert.Equal(["Rain"], order);
    }

    [Fact]
    public void AGemThatNeedsAGemThatDoesNotLoadIsLeftOut()
    {
        Shelf shelf = new(CreateGem("Rain", "Sky"), CreateGem("Sky"), CreateGem("Fog")) { Broken = "Sky" };

        IEnumerable<string> order = shelf.Resolve(["Rain", "Fog"]);

        Assert.Equal(["Fog"], order);
    }

    [Fact]
    public void TheGemsOfACycleAndThoseThatNeedThemAreLeftOut()
    {
        Shelf shelf = new(
            CreateGem("Hen", "Egg"),
            CreateGem("Egg", "Hen"),
            CreateGem("Omelet", "Egg"),
            CreateGem("Fog")
        );

        IEnumerable<string> order = shelf.Resolve(["Hen", "Egg", "Omelet", "Fog"]);

        Assert.Equal(["Fog"], order);
    }

    [Fact]
    public void ACycleIsAnErrorThatNamesIt()
    {
        Shelf shelf = new(CreateGem("Hen", "Egg"), CreateGem("Egg", "Hen"));

        shelf.Resolve(["Hen", "Egg"]);

        Assert.Contains(shelf.Errors, static line => line.Contains("cycle", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Rain@1")]
    [InlineData("Rain@1.2")]
    [InlineData("Rain@1.2.3")]
    public void AGemOfTheAskedVersionStarts(string listed)
    {
        Shelf shelf = new(CreateGem("Rain"));

        IEnumerable<string> order = shelf.Resolve([listed]);

        Assert.Equal(["Rain"], order);
    }

    [Theory]
    [InlineData("Rain@2")]
    [InlineData("Rain@1.3")]
    [InlineData("Rain@1.2.4")]
    [InlineData("Rain@1.2.3.4.5")]
    [InlineData("Rain@new")]
    public void AGemOfAnotherVersionIsAnErrorWithTheAskedVersion(string listed)
    {
        Shelf shelf = new(CreateGem("Rain"));

        shelf.Resolve([listed]);

        Assert.Contains(listed.Split('@')[1], Assert.Single(shelf.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void TheCodeOfAProjectWithTheNameOfAListedGemIsAnErrorWithTheName()
    {
        Shelf shelf = new(CreateGem("Rain"));

        shelf.Resolve(["Rain"], project: "Rain");

        Assert.Contains("Rain", Assert.Single(shelf.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void TheCodeOfAProjectThatIsNotFoundLeavesTheListedGems()
    {
        Shelf shelf = new(CreateGem("Rain"));

        IEnumerable<string> order = shelf.Resolve(["Rain"], project: "Garden");

        Assert.Equal(["Rain"], order);
    }

    [Fact]
    public void EachListedGemIsAddedBeforeAnyLoads()
    {
        Shelf shelf = new(CreateGem("Rain"), CreateGem("Fog"));

        shelf.Resolve(["Rain", "Fog"], project: null);

        Assert.Equal(["add Rain", "add Fog", "load Rain", "load Fog"], shelf.Steps);
    }

    private static RegisteredGem CreateGem(string name, params ImmutableArray<string> needs) =>
        new(
            name,
            "Tests",
            string.Empty,
            new Version(1, 2, 3),
            GemDescription.Describe(name, static _ => { }),
            needs,
            null
        );

    // The gems that a run can find. The code of the gem that Broken names does not load.
    private sealed class Shelf(params ImmutableArray<RegisteredGem> gems)
    {
        private readonly Lines _lines = new();

        public string? Broken { get; init; }

        public List<string> Steps { get; } = [];

        public IReadOnlyList<string> Errors => _lines.Errors;

        public IEnumerable<string> Resolve(ImmutableArray<string> listed, string? project = null)
        {
            Log log = new(new FakeTime());
            using Subscription logged = log.Register(_lines);

            return GemOrder.Resolve(listed, project, (name, _) => Add(name), Load, log).Select(static gem => gem.Name);
        }

        private Result Add(string name)
        {
            Steps.Add($"add {name}");

            return gems.Any(gem => gem.Name == name) ? Result.Success() : Result.Failure("it has no code.");
        }

        private Result<RegisteredGem> Load(string name)
        {
            Steps.Add($"load {name}");

            return name == Broken
                ? Result.Failure($"Gem {name} does not load.")
                : Result.Success(gems.Single(gem => gem.Name == name));
        }
    }
}
