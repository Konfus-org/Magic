using Magic.Resources.Components;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The contacts of a body, compared by what they hold.
/// </summary>
public sealed class ContactsTests
{
    [Fact]
    public void ContactsWithTheSameContactInEachSlotAreEqual()
    {
        Contacts first = default;
        first[7] = new Contact { Impulse = 2 };
        Contacts second = default;
        second[7] = new Contact { Impulse = 2 };

        bool areEqual = first == second;

        Assert.True(areEqual);
    }

    [Fact]
    public void ContactsWithAnotherContactInTheLastSlotAreNotEqual()
    {
        Contacts first = default;
        first[7] = new Contact { Impulse = 2 };
        Contacts second = default;
        second[7] = new Contact { Impulse = 3 };

        bool areEqual = first == second;

        Assert.False(areEqual);
    }
}
