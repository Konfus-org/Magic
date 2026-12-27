using Magic.CLI;
using Magic.Files;
using Magic.Setting;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Host.Tests.CLI;

/// <summary>
/// The command line of the process, as it sets the app and the settings.
/// </summary>
/// <remarks>
/// <c>open</c> sets the project, and each option applies before its command. A line with no command or with an unknown
/// option does not apply.
/// </remarks>
public sealed class LaunchOptionsTests
{
    private const string ProjectPath = "Game/Game.magic";

    [Fact]
    public void OpenSetsTheProjectOfTheFile()
    {
        using TestRun run = new();
        run.Files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        Result read = Read(run, "open", ProjectPath);

        Assert.True(read.Ok);
        Assert.Equal(ProjectPath, run.Get<App>().Project?.Path);
    }

    [Fact]
    public void HeadlessMakesTheRunHeadless()
    {
        using TestRun run = new();
        run.Files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        Read(run, "open", ProjectPath, "--headless");

        Assert.True(run.Get<App>().IsHeadless);
    }

    [Fact]
    public void NameNamesTheApp()
    {
        using TestRun run = new();
        run.Files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        Read(run, "open", ProjectPath, "--name", "my run");

        Assert.Equal("my run", run.Get<App>().Name);
    }

    [Fact]
    public void OwnerNamesTheAppThatStartedMagic()
    {
        using TestRun run = new();
        run.Files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        Read(run, "open", ProjectPath, "--owner", "Wizard");

        Assert.Equal("Wizard", run.Get<App>().Owner?.Name);
    }

    [Fact]
    public void ALineWithNoCommandDoesNotApply()
    {
        using TestRun run = new();

        Result read = Read(run, "--headless");

        Assert.False(read.Ok);
    }

    [Fact]
    public void AnUnknownOptionDoesNotApply()
    {
        using TestRun run = new();

        Result read = Read(run, "open", ProjectPath, "--no-such-option");

        Assert.False(read.Ok);
    }

    private static Result Read(TestRun run, params string[] commandLine) =>
        LaunchOptions.Read(
            commandLine,
            run.Get<App>(),
            run.Get<Settings>(),
            run.Files,
            run.Get<JsonDialect>(),
            (_, _) => Result.Success(0),
            run.Get<Log>()
        );
}
