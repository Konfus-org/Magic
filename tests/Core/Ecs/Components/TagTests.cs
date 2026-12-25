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
        Tag first = Tag.From("door");

        Tag second = Tag.From("door");

        Assert.Equal(first, second);
    }

    [Fact]
    public void FromGivesDifferentTagsForDifferentNames()
    {
        Tag door = Tag.From("door");

        Tag window = Tag.From("window");

        Assert.NotEqual(door, window);
    }

    [Fact]
    public void GetNameGivesTheNameThatMadeTheTag()
    {
        Tag door = Tag.From("door");

        string? name = door.GetName();

        Assert.Equal("door", name);
    }

    [Fact]
    public void FromThrowsForAnEmptyName() => Assert.Throws<ArgumentException>(() => Tag.From(string.Empty));

    [Fact]
    public void ATagMadeFromANameIsValid()
    {
        Tag door = Tag.From("door");

        Assert.True(door.IsValid);
    }
}
