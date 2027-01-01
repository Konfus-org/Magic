using Magic.Gem;
using Xunit;

namespace Magic.Tests.Gem;

/// <summary>
/// What the entry of a gem's assembly says of the gem.
/// </summary>
public sealed class GemEntryAttributeTests
{
    [Theory]
    [InlineData("", null)]
    [InlineData("Garden/Resources", "Garden/Resources")]
    public void TheResourcesOfAGemAreItsFolderOfAssetsOrNone(string folder, string? resources)
    {
        GardenEntry entry = new(folder);

        Assert.Equal(resources, entry.Resources);
    }

    // The build writes such an entry in the assembly of a gem.
    private sealed class GardenEntry(string resources) : GemEntryAttribute(resources)
    {
        public override void Register(GemRegistration gem) { }
    }
}
