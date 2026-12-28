using Magic.Projects;
using Magic.Testing;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests;

/// <summary>
/// The run of an app ends on an exit, a restart, a new project and a new mode.
/// </summary>
/// <remarks>
/// The next run gets a new lifetime, unless the process exits. An exit waits for the work that must finish.
/// </remarks>
public sealed class AppTests
{
    [Fact]
    public void ExitEndsTheRun()
    {
        using App app = CreateApp();

        app.Exit();

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void RestartEndsTheRun()
    {
        using App app = CreateApp();

        app.Restart();

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void RestartDoesNotEndTheProcess()
    {
        using App app = CreateApp();

        app.Restart();

        Assert.False(app.IsExiting);
    }

    [Fact]
    public void TheRunAfterARestartHasANewLifetime()
    {
        using App app = CreateApp();
        app.Restart();

        app.Start();

        Assert.False(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheRunAfterAnExitIsEnded()
    {
        using App app = CreateApp();
        app.Exit();

        app.Start();

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void ANewProjectEndsTheRun()
    {
        using App app = CreateApp();

        app.Project = CreateProject("First.magic");

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheSameProjectFileDoesNotEndTheRun()
    {
        using App app = CreateApp();
        app.Project = CreateProject("First.magic");
        app.Start();

        app.Project = CreateProject("First.magic");

        Assert.False(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void ANewModeEndsTheRun()
    {
        using App app = CreateApp();

        app.IsHeadless = true;

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheNameIsTheNameOfTheProjectWhenNoneIsGiven()
    {
        using App app = CreateApp();

        app.Project = CreateProject("First.magic");

        Assert.Equal("Game", app.Name);
    }

    [Fact]
    public void AGivenNameTakesThePlaceOfTheNameOfTheProject()
    {
        using App app = CreateApp();
        app.Project = CreateProject("First.magic");

        app.Name = "my run";

        Assert.Equal("my run", app.Name);
    }

    [Fact]
    public void ExitWaitsForWorkThatMustFinish()
    {
        using App app = CreateApp();
        using MustFinish save = new(app, "the save", TimeSpan.FromHours(1));

        app.Exit();

        Assert.False(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void ExitGoesOnWhenTheWorkThatMustFinishEnds()
    {
        using App app = CreateApp();
        MustFinish save = new(app, "the save", TimeSpan.FromHours(1));
        app.Exit();

        save.Dispose();

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    // The clock stands still, so no time limit of the exit passes.
    private static App CreateApp() => new(new FakeTime(), _ => { }, new Log(new FakeTime()));

    private static Project CreateProject(string path) =>
        new()
        {
            Name = "Game",
            Gems = [],
            Path = path,
        };
}
