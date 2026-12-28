using Magic.Setting;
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
public sealed class CommandLineTests : IDisposable
{
    private const string ProjectPath = "Game/Game.magic";

    private readonly MemoryFileSystem _files = new();

    private readonly Lines _logged = new();

    private App? _app;

    public void Dispose() => _app?.Dispose();

    [Fact]
    public void OpenSetsTheProjectOfTheFile()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        App app = Launch("open", ProjectPath);

        Assert.Equal(ProjectPath, app.Project?.Path);
    }

    [Fact]
    public void HeadlessMakesTheRunHeadless()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        App app = Launch("open", ProjectPath, "--headless");

        Assert.True(app.IsHeadless);
    }

    [Fact]
    public void NameNamesTheApp()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        App app = Launch("open", ProjectPath, "--name", "my run");

        Assert.Equal("my run", app.Name);
    }

    [Fact]
    public void OwnerNamesTheAppThatStartedMagic()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        App app = Launch("open", ProjectPath, "--owner", "Wizard");

        Assert.Equal("Wizard", app.Owner?.Name);
    }

    [Fact]
    public void ALineWithNoCommandDoesNotApply()
    {
        App app = Launch("--headless");

        Assert.Equal(1, app.Run());
    }

    [Fact]
    public void AnUnknownOptionDoesNotApply()
    {
        App app = Launch("open", ProjectPath, "--no-such-option");

        Assert.Equal(1, app.Run());
    }

    [Theory]
    [InlineData("--verbosity")]
    [InlineData("-v")]
    public void VerbositySetsTheLowestLevelOfTheLog(string option)
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        App app = Launch("open", ProjectPath, option, "warn");

        Assert.Equal(Log.Level.Warn, app.Services.Get<Log>().MinLevel);
    }

    [Fact]
    public void FailOnErrorMakesAnErrorEndTheProcess()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");

        App app = Launch("open", ProjectPath, "--fail-on-error");

        Assert.True(app.Services.Get<Log>().IsErrorFatal);
    }

    [Fact]
    public void ConfigureKeepsEachValueForTheGemThatHasTheSetting()
    {
        _files.WriteText(ProjectPath, """{ "name": "Game", "gems": [] }""");
        App app = Launch("open", ProjectPath, "--configure", "Garden.Soil=wet", "Garden.Trees=5");

        // No gem has them here, so the settings say which ones they kept.
        app.Services.Get<Settings>().ReportUnknownKeys();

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

        App app = Launch("open", ProjectPath, "--configure", "Garden.Soil");

        Assert.Contains("Garden.Soil", Assert.Single(_logged.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void AProjectThatDoesNotReadIsAnErrorWithItsPath()
    {
        App app = Launch("open", ProjectPath);

        Assert.Contains(ProjectPath, Assert.Single(_logged.Errors), StringComparison.Ordinal);
    }

    // The app as the process starts it with a command line. The log keeps its lines for a sink that comes later.
    private App Launch(params string[] commandLine)
    {
        _app = new FakeContext(_files).CreateApp(commandLine);
        _app.Services.Get<Log>().Register(_logged);

        return _app;
    }
}
