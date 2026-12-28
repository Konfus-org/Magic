using Magic.Graphics.Api;
using Xunit;

namespace Magic.Tests.Graphics.Api;

/// <summary>
/// The count of the levels of a texture down to one texel.
/// </summary>
public sealed class TextureDescriptionTests
{
    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(256, 256, 9)]
    [InlineData(255, 16, 8)]
    [InlineData(16, 300, 9)]
    public void TheLargerSideSetsTheCountOfLevels(int width, int height, int levels)
    {
        int count = TextureDescription.GetFullLevelCount(width, height);

        Assert.Equal(levels, count);
    }
}
