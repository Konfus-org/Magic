using Magic.Projects;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Projects;

/// <summary>
/// What the gems of a run declare by name, such as a component or a script class.
/// </summary>
public sealed class NamedTests
{
    [Fact]
    public void FindGivesTheValueOfAName()
    {
        Named<string> named = new("tool");
        using Subscription registered = named.Register("Shed", [("Saw", "a saw")]);

        Result<string> found = named.Find("Saw");

        Assert.Equal("a saw", found.Value);
    }

    [Fact]
    public void FindFailsForANameThatNoGemDeclares()
    {
        Named<string> named = new("tool");
        using Subscription registered = named.Register("Shed", [("Saw", "a saw")]);

        Result<string> found = named.Find("Axe");

        Assert.False(found.Ok);
    }

    [Fact]
    public void FindFailsForANameThatTwoGemsDeclare()
    {
        Named<string> named = new("tool");
        using Subscription shed = named.Register("Shed", [("Saw", "the saw of the shed")]);
        using Subscription barn = named.Register("Barn", [("Saw", "the saw of the barn")]);

        Result<string> found = named.Find("Saw");

        Assert.False(found.Ok);
    }

    [Fact]
    public void AllGivesTheValuesInTheOrderOfTheirNames()
    {
        Named<string> named = new("tool");
        using Subscription shed = named.Register("Shed", [("Saw", "a saw"), ("Axe", "an axe")]);
        using Subscription barn = named.Register("Barn", [("Hoe", "a hoe")]);

        IEnumerable<string> all = named.All;

        Assert.Equal(["an axe", "a hoe", "a saw"], all);
    }

    [Fact]
    public void TheEndOfARegistrationRemovesItsNames()
    {
        Named<string> named = new("tool");
        Subscription registered = named.Register("Shed", [("Saw", "a saw")]);

        registered.Dispose();

        Assert.False(named.Find("Saw").Ok);
    }

    [Fact]
    public void TheEndOfARegistrationKeepsTheNamesOfTheOtherGems()
    {
        Named<string> named = new("tool");
        Subscription shed = named.Register("Shed", [("Saw", "a saw")]);
        using Subscription barn = named.Register("Barn", [("Hoe", "a hoe")]);

        shed.Dispose();

        Assert.Equal("a hoe", named.Find("Hoe").Value);
    }

    [Fact]
    public void ANameOfTwoGemsIsFoundWhenOneOfThemEnds()
    {
        Named<string> named = new("tool");
        Subscription shed = named.Register("Shed", [("Saw", "the saw of the shed")]);
        using Subscription barn = named.Register("Barn", [("Saw", "the saw of the barn")]);

        shed.Dispose();

        Assert.Equal("the saw of the barn", named.Find("Saw").Value);
    }
}
