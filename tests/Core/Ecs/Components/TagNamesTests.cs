using Magic.Ecs.Components;
using Magic.Testing;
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

    [Fact]
    public void ARunDoesNotKnowTheTagsOfAnotherRun()
    {
        using TestRun run = new();
        using TestRun other = new();
        Tag door = other.Get<TagNames>().Add("door");

        string? name = run.Get<TagNames>().Find(door);

        Assert.Null(name);
    }
}
