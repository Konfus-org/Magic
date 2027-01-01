using Magic.Ecs.Components;
using Magic.Resources.Components;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The tags of an entity: a small set with no order.
/// </summary>
public sealed class TagsTests
{
    [Fact]
    public void AddKeepsTheTag()
    {
        Tags tags = default;

        tags.Add(new Tag(5));

        Assert.True(tags.Has(new Tag(5)));
    }

    [Fact]
    public void AddRefusesTheNoneTag()
    {
        Tags tags = default;

        bool added = tags.Add(Tag.None);

        Assert.False(added);
    }

    [Fact]
    public void AddRefusesATagThatIsHeld()
    {
        Tags tags = default;
        tags.Add(new Tag(5));

        bool added = tags.Add(new Tag(5));

        Assert.False(added);
    }

    [Fact]
    public void AddRefusesATagWhenEachSlotIsTaken()
    {
        Tags tags = default;
        for (int id = 1; id <= Tags.Capacity; id++)
        {
            tags.Add(new Tag(id));
        }

        bool added = tags.Add(new Tag(Tags.Capacity + 1));

        Assert.False(added);
    }

    [Fact]
    public void HasIsFalseForTheNoneTag()
    {
        Tags tags = default;

        bool has = tags.Has(Tag.None);

        Assert.False(has);
    }

    [Fact]
    public void TagsWithTheSameTagsInAnotherOrderAreEqual()
    {
        Tags first = default;
        first.Add(new Tag(5));
        first.Add(new Tag(9));
        Tags second = default;
        second.Add(new Tag(9));
        second.Add(new Tag(5));

        Assert.Equal(first, second);
    }

    [Fact]
    public void TagsWithOneMoreTagAreNotEqual()
    {
        Tags first = default;
        first.Add(new Tag(5));
        Tags second = default;
        second.Add(new Tag(5));
        second.Add(new Tag(9));

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void EqualTagsInAnotherOrderHaveOneHashCode()
    {
        Tags first = default;
        first.Add(new Tag(5));
        first.Add(new Tag(9));
        Tags second = default;
        second.Add(new Tag(9));
        second.Add(new Tag(5));

        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }
}
