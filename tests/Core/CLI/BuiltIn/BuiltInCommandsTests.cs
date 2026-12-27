using System.Text.Json.Nodes;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// The commands of Core that have no class of their own: <c>exit</c> and <c>restart</c> end the run, and <c>save
/// settings</c> saves the settings.
/// </summary>
public sealed class BuiltInCommandsTests
{
    [Fact]
    public void ExitEndsTheRun()
    {
        using CliRun cli = new();

        cli.Enter("exit");

        Assert.True(cli.Run.Get<App>().Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void RestartEndsTheRun()
    {
        using CliRun cli = new();

        cli.Enter("restart");

        Assert.True(cli.Run.Get<App>().Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void SaveSettingsWritesAChangedSettingToTheFileOfTheProject()
    {
        using CliRun cli = new();
        cli.Enter("set Rendering.Output.ColorBits 5");

        cli.Enter("save settings");

        string file = cli.Run.Folders.RelativeToUser(TestRun.ProjectFolder, "Settings.json");
        JsonNode? saved = JsonNode.Parse(cli.Run.Files.ReadBytes(file).Value);
        Assert.Equal(5, (int?)saved?["Rendering.Output.ColorBits"]);
    }
}
