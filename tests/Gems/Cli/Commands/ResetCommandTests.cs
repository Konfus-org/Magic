using Magic.Graphics.Output;
using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests.Commands;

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
        output.ColorBits = 3;

        cli.Enter("reset Rendering.Output.ColorBits");

        Assert.Equal(new OutputSettings().ColorBits, output.ColorBits);
    }

    [Fact]
    public void ResetPutsEachSettingOfACategoryBackAtItsDefault()
    {
        using CliRun cli = new();
        OutputSettings output = cli.Run.Get<OutputSettings>();
        output.ColorBits = 3;
        output.CoverFadeSec = 9;

        cli.Enter("reset Rendering.Output");

        Assert.Equal(
            (new OutputSettings().ColorBits, new OutputSettings().CoverFadeSec),
            (output.ColorBits, output.CoverFadeSec)
        );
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
}
