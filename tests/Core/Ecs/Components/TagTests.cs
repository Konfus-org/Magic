using Magic.Ecs.Components;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// A tag: a name as a number.
/// </summary>
public sealed class TagTests
{
    [Fact]
    public void FromGivesOneTagForOneName()
    {
        Tag first = Tag.Create("door");

        Tag second = Tag.Create("door");

        Assert.Equal(first, second);
    }

    [Fact]
    public void FromGivesDifferentTagsForDifferentNames()
    {
        Tag door = Tag.Create("door");

        Tag window = Tag.Create("window");

        Assert.NotEqual(door, window);
    }

    [Fact]
    public void CreateThrowsForAnEmptyName() => Assert.Throws<ArgumentException>(() => Tag.Create(string.Empty));

    [Fact]
    public void ATagMadeFromANameIsValid()
    {
        Tag door = Tag.Create("door");

        Assert.True(door.IsValid);
    }
}
