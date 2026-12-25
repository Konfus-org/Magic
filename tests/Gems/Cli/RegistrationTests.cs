using Magic.Files;
using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// The commands of the gem that have no class of their own: <c>exit</c> and <c>restart</c> end the run, and <c>save
/// settings</c> saves the settings.
/// </summary>
public sealed class RegistrationTests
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
    public void SaveSettingsWritesAFile()
    {
        using CliRun cli = new();
        cli.Enter("set Rendering.Output.ColorBits 5");

        cli.Enter("save settings");

        Assert.True(cli.Run.Files.FileExists(Folders.RelativeToUser(TestRun.ProjectFolder, "Settings.json")));
    }
}
