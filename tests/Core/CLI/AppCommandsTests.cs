using Magic.Testing;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.CLI;

/// <summary>
/// The command line of the process, as it sets the app and the settings.
/// </summary>
/// <remarks>
/// <c>open</c> sets the project, and each option applies before it. A line with no command or with an unknown option
/// does not run.
/// </remarks>
public sealed class AppCommandsTests : IDisposable
{
    private const string ProjectPath = "Game/Game.magic";

    private readonly MemoryFileSystem _files = new();

    private readonly Lines _logged = new();

    private readonly App _app;

    public AppCommandsTests()
    {
        _app = new FakeContext(_files).CreateApp();
        _app.Log.Register(_logged);
    }

    public void Dispose() => _app.Dispose();

    [Fact]
    public void OpenSetsTheProjectOfTheFile()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        _app.RunCommandLine(["open", ProjectPath]);

        Assert.Equal(ProjectPath, _app.Project?.Path);
    }

    [Fact]
    public void HeadlessMakesTheRunHeadless()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        _app.RunCommandLine(["open", ProjectPath, "--headless"]);

        Assert.True(_app.IsHeadless);
    }

    [Fact]
    public void NameNamesTheApp()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        _app.RunCommandLine(["open", ProjectPath, "--name", "my run"]);

        Assert.Equal("my run", _app.Name);
    }

    [Fact]
    public void OwnerNamesTheAppThatStartedMagic()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        _app.RunCommandLine(["open", ProjectPath, "--owner", "Wizard"]);

        Assert.Equal("Wizard", _app.Owner?.Name);
    }

    [Fact]
    public void ALineWithNoCommandDoesNotApply()
    {
        _app.RunCommandLine(["--headless"]);

        Assert.Equal(1, _app.Run());
    }

    [Fact]
    public void AnUnknownOptionDoesNotApply()
    {
        _app.RunCommandLine(["open", ProjectPath, "--no-such-option"]);

        Assert.Equal(1, _app.Run());
    }

    [Theory]
    [InlineData("--verbosity")]
    [InlineData("-v")]
    public void VerbositySetsTheLowestLevelOfTheLog(string option)
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        _app.RunCommandLine(["open", ProjectPath, option, "warn"]);

        Assert.Equal(Log.Level.Warn, _app.Log.MinLevel);
    }

    [Fact]
    public void FailOnErrorMakesAnErrorEndTheProcess()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        _app.RunCommandLine(["open", ProjectPath, "--fail-on-error"]);

        Assert.True(_app.Log.IsErrorFatal);
    }

    [Fact]
    public void ConfigureKeepsEachValueForTheGemThatHasTheSetting()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");
        _app.RunCommandLine(["open", ProjectPath, "--configure", "Garden.Soil=wet", "Garden.Trees=5"]);

        // No gem has them here, so the settings say which ones they kept.
        _app.Settings.ReportUnknownKeys();

        Assert.Collection(
            _logged.Errors,
            static line => Assert.Contains("Garden.Soil", line, StringComparison.Ordinal),
            static line => Assert.Contains("Garden.Trees", line, StringComparison.Ordinal)
        );
    }

    [Fact]
    public void ConfigureOfATextWithNoValueIsAnErrorWithTheText()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        _app.RunCommandLine(["open", ProjectPath, "--configure", "Garden.Soil"]);

        Assert.Contains("Garden.Soil", Assert.Single(_logged.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void AProjectThatDoesNotReadIsAnErrorWithItsPath()
    {
        _app.RunCommandLine(["open", ProjectPath]);

        Assert.Contains(ProjectPath, Assert.Single(_logged.Errors), StringComparison.Ordinal);
    }
}
