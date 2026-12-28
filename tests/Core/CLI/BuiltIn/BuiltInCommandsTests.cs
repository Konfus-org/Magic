using System.Text.Json;
using System.Text.Json.Nodes;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// The commands of Core whose tests have no class of their own.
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

    [Fact]
    public void ExitNowEndsTheProcessWithNoError()
    {
        using CliRun cli = new();

        cli.Enter("exit --now");

        Assert.Equal(0, cli.Run.ExitCode);
    }

    [Fact]
    public void ExitNowDoesNotWaitForTheStartOfTheWorld()
    {
        using CliRun cli = new(
            new TestProject { Assets = Scene.Assets, EntryPoint = new AssetHandle<Domain>(Scene.YardId) },
            Scene.Register,
            static gem => gem.Provides(static _ => new EndlessLoad())
        );
        cli.Run.BeginWorld();

        cli.Terminal.Enter("exit --now");
        cli.Run.UpdateUntil(() => cli.Run.ExitCode is not null);

        Assert.False(cli.Run.Get<World>().Started.IsCompleted);
    }

    [Theory]
    [InlineData("wait drawn")]
    [InlineData("query resources")]
    public void ACommandThatAsksTheGpuFailsInARunWithoutOne(string line)
    {
        using CliRun cli = new();

        cli.Enter(line);

        Assert.Contains("GPU", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void FlushFreesTheScriptStateThatNoEntityHolds()
    {
        using CliRun cli = new();
        ScriptValueSets sets = cli.Run.Get<World>().ScriptValueSets;
        ScriptValues state = sets.Add([KeyValuePair.Create("health", JsonElement.Parse("3"))]);

        cli.Enter("flush");

        Assert.Empty(sets.Get(state));
    }
}
