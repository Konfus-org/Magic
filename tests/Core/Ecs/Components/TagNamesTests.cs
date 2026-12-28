using Magic.Ecs.Components;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The names of the tags of a run.
/// </summary>
public sealed class TagNamesTests
{
    [Fact]
    public void FindGivesTheNameThatMadeTheTag()
    {
        TagNames names = new();
        Tag door = names.Add("door");

        string? name = names.Find(door);

        Assert.Equal("door", name);
    }

    [Fact]
    public void AddGivesTheTagOfTheName()
    {
        TagNames names = new();

        Tag door = names.Add("door");

        Assert.Equal(Tag.Create("door"), door);
    }
}
