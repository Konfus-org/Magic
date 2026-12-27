using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>query settings</c> prints the settings: each one, those of a category, or one.
/// </summary>
[Collection<ArchWorlds>]
public sealed class SettingsQueryTests
{
    [Fact]
    public void QuerySettingsPrintsTheSettingsOfEachCategory()
    {
        using CliRun cli = new();

        cli.Enter("query settings");

        Assert.Contains(
            cli.GetColumn("settings", "key"),
            key => !key.StartsWith("Rendering.Output.", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void QuerySettingsOfACategoryPrintsOnlyItsSettings()
    {
        using CliRun cli = new();

        cli.Enter("query settings Rendering.Output");

        Assert.All(
            cli.GetColumn("settings", "key"),
            key => Assert.StartsWith("Rendering.Output.", key, StringComparison.Ordinal)
        );
    }

    [Fact]
    public void QuerySettingsOfAKeyPrintsThatSetting()
    {
        using CliRun cli = new();

        cli.Enter("query settings Rendering.Output.ColorBits");

        Assert.Equal(["Rendering.Output.ColorBits"], cli.GetColumn("settings", "key"));
    }

    [Fact]
    public void QuerySettingsPrintsTheValueOfEachSetting()
    {
        using CliRun cli = new();

        cli.Enter("query settings Rendering.Output.ColorBits");

        Assert.Equal(8, (int?)cli.LastResult?["settings"]?[0]?["value"]);
    }
}
