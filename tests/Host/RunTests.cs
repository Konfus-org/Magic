using Magic.Projects;
using Magic.Testing;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Host.Tests;

/// <summary>
/// Which project the next run plays: only the same one takes up the world of the run that ends.
/// </summary>
public sealed class RunTests
{
    [Fact]
    public void ARestartPlaysTheProjectAgain()
    {
        using TestRun run = new();
        App app = run.Get<App>();
        Project project = GetProject(app);
        app.Restart();

        bool isNext = Run.IsNext(app, project, run.Get<Log>());

        Assert.True(isNext);
    }

    [Fact]
    public void AProjectIsNotNextWhenAnotherOneOpens()
    {
        using TestRun run = new();
        App app = run.Get<App>();
        Project project = GetProject(app);
        app.Project = project with { Path = "Other/Other.magic" };

        bool isNext = Run.IsNext(app, project, run.Get<Log>());

        Assert.False(isNext);
    }

    [Fact]
    public void NoProjectIsNextAfterAnExit()
    {
        using TestRun run = new();
        App app = run.Get<App>();
        app.Exit();

        bool isNext = Run.IsNext(app, GetProject(app), run.Get<Log>());

        Assert.False(isNext);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AnErrorStopsTheNextRunOnlyWhenErrorsAreFatal(bool isFatal, bool expected)
    {
        using TestRun run = new();
        App app = run.Get<App>();
        Log log = run.Get<Log>();
        log.IsErrorFatal = isFatal;
        log.Error("A lamp broke.");

        bool isNext = Run.IsNext(app, GetProject(app), log);

        Assert.Equal(expected, isNext);
    }

    private static Project GetProject(App app) =>
        app.Project ?? throw new InvalidOperationException("The run has no project.");
}
