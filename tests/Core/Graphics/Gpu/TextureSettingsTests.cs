using Magic.Graphics.Gpu;
using Xunit;
using ProcessLog = Magic.Debugging.ProcessLog;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The texture settings keep the anisotropy in the range that a sampler takes.
/// </summary>
public sealed class TextureSettingsTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(32, 16)]
    public void AnisotropyOutOfRangeBecomesTheNearestInRange(int given, int kept)
    {
        TextureSettings textures = new(ProcessLog.One) { Anisotropy = given };

        Assert.Equal(kept, textures.Anisotropy);
    }
}
