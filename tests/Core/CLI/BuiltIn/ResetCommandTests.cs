using Magic.Graphics.Output;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>reset</c> puts a setting, or each setting of a category, back at its default.
/// </summary>
public sealed class ResetCommandTests
{
    [Fact]
    public void ResetPutsASettingBackAtItsDefault()
    {
        using CliRun cli = new();
        OutputSettings output = cli.Run.Get<OutputSettings>();
        int atStart = output.ColorBits;
        output.ColorBits = 3;

        cli.Enter("reset Rendering.Output.ColorBits");

        Assert.Equal(atStart, output.ColorBits);
    }

    [Fact]
    public void ResetPutsEachSettingOfACategoryBackAtItsDefault()
    {
        using CliRun cli = new();
        OutputSettings output = cli.Run.Get<OutputSettings>();
        (int, bool) atStart = (output.ColorBits, output.Dithering);
        output.ColorBits = 3;
        output.Dithering = !output.Dithering;

        cli.Enter("reset Rendering.Output");

        Assert.Equal(atStart, (output.ColorBits, output.Dithering));
    }

    [Fact]
    public void ResetLeavesTheSettingsOfTheOtherCategories()
    {
        using CliRun cli = new();
        OutputSettings output = cli.Run.Get<OutputSettings>();
        output.ColorBits = 3;

        cli.Enter("reset Rendering.Textures");

        Assert.Equal(3, output.ColorBits);
    }

    [Fact]
    public void ResetOfASettingThatNoGemHasFailsWithItsKey()
    {
        using CliRun cli = new();

        cli.Enter("reset Rendering.Fog");

        Assert.Contains("Rendering.Fog", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }
}
