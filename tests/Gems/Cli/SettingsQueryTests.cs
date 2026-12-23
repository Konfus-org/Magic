using System.Linq;
using System.Text.Json.Nodes;
using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// <c>query settings</c> prints the settings: each one, those of a category, or one.
/// </summary>
public sealed class SettingsQueryTests
{
    [Fact]
    public void QuerySettingsPrintsTheSettingsOfEachCategory()
    {
        using CliRun cli = new();

        cli.Enter("query settings");

        Assert.Contains(GetKeys(cli), key => !key.StartsWith("Rendering.Output.", StringComparison.Ordinal));
    }

    [Fact]
    public void QuerySettingsOfACategoryPrintsOnlyItsSettings()
    {
        using CliRun cli = new();

        cli.Enter("query settings Rendering.Output");

        Assert.All(GetKeys(cli), key => Assert.StartsWith("Rendering.Output.", key, StringComparison.Ordinal));
    }

    [Fact]
    public void QuerySettingsOfAKeyPrintsThatSetting()
    {
        using CliRun cli = new();

        cli.Enter("query settings Rendering.Output.ColorBits");

        Assert.Equal(["Rendering.Output.ColorBits"], GetKeys(cli));
    }

    [Fact]
    public void QuerySettingsPrintsTheValueOfEachSetting()
    {
        using CliRun cli = new();

        cli.Enter("query settings Rendering.Output.ColorBits");

        Assert.Equal(8, (int?)cli.LastResult?["settings"]?[0]?["value"]);
    }

    private static string[] GetKeys(CliRun cli) =>
        [.. (cli.LastResult?["settings"] as JsonArray ?? []).Select(row => (string?)row?["key"] ?? string.Empty)];
}
