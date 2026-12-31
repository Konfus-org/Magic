using Magic.Gem;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Gem;

/// <summary>
/// What the gems of a run declare by name, such as a component type or a script type.
/// </summary>
public sealed class TypeRegistryTests
{
    [Fact]
    public void FindGivesTheValueOfAName()
    {
        TypeRegistry<string> named = new("tool");
        using Subscription registered = named.Register("Shed", [("Saw", "a saw")]);

        Result<string> found = named.Find("Saw");

        Assert.Equal("a saw", found.Value);
    }

    [Fact]
    public void FindFailsForANameThatNoGemDeclares()
    {
        TypeRegistry<string> named = new("tool");
        using Subscription registered = named.Register("Shed", [("Saw", "a saw")]);

        Result<string> found = named.Find("Axe");

        Assert.False(found.Ok);
    }

    [Fact]
    public void FindFailsForANameThatTwoGemsDeclare()
    {
        TypeRegistry<string> named = new("tool");
        using Subscription shed = named.Register("Shed", [("Saw", "the saw of the shed")]);
        using Subscription barn = named.Register("Barn", [("Saw", "the saw of the barn")]);

        Result<string> found = named.Find("Saw");

        Assert.False(found.Ok);
    }

    [Fact]
    public void AllGivesTheValuesInTheOrderOfTheirNames()
    {
        TypeRegistry<string> named = new("tool");
        using Subscription shed = named.Register("Shed", [("Saw", "a saw"), ("Axe", "an axe")]);
        using Subscription barn = named.Register("Barn", [("Hoe", "a hoe")]);

        IEnumerable<string> all = named.All;

        Assert.Equal(["an axe", "a hoe", "a saw"], all);
    }

    [Fact]
    public void TheEndOfARegistrationRemovesItsNames()
    {
        TypeRegistry<string> named = new("tool");
        Subscription registered = named.Register("Shed", [("Saw", "a saw")]);

        registered.Dispose();

        Assert.False(named.Find("Saw").Ok);
    }

    [Fact]
    public void TheEndOfARegistrationKeepsTheNamesOfTheOtherGems()
    {
        TypeRegistry<string> named = new("tool");
        Subscription shed = named.Register("Shed", [("Saw", "a saw")]);
        using Subscription barn = named.Register("Barn", [("Hoe", "a hoe")]);

        shed.Dispose();

        Assert.Equal("a hoe", named.Find("Hoe").Value);
    }

    [Fact]
    public void ANameOfTwoGemsIsFoundWhenOneOfThemEnds()
    {
        TypeRegistry<string> named = new("tool");
        Subscription shed = named.Register("Shed", [("Saw", "the saw of the shed")]);
        using Subscription barn = named.Register("Barn", [("Saw", "the saw of the barn")]);

        shed.Dispose();

        Assert.Equal("the saw of the barn", named.Find("Saw").Value);
    }
}
