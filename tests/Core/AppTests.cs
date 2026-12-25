using Magic.Projects;
using Xunit;
using ProcessLog = Magic.Debugging.ProcessLog;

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
        using App app = new(ProcessLog.One);

        app.Exit();

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void RestartEndsTheRun()
    {
        using App app = new(ProcessLog.One);

        app.Restart();

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void RestartDoesNotEndTheProcess()
    {
        using App app = new(ProcessLog.One);

        app.Restart();

        Assert.False(app.IsExiting);
    }

    [Fact]
    public void TheRunAfterARestartHasANewLifetime()
    {
        using App app = new(ProcessLog.One);
        app.Restart();

        app.Start();

        Assert.False(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheRunAfterAnExitIsEnded()
    {
        using App app = new(ProcessLog.One);
        app.Exit();

        app.Start();

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void ANewProjectEndsTheRun()
    {
        using App app = new(ProcessLog.One);

        app.Project = CreateProject("First.magic");

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheSameProjectFileDoesNotEndTheRun()
    {
        using App app = new(ProcessLog.One) { Project = CreateProject("First.magic") };
        app.Start();

        app.Project = CreateProject("First.magic");

        Assert.False(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void ANewModeEndsTheRun()
    {
        using App app = new(ProcessLog.One);

        app.IsHeadless = true;

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheNameIsTheNameOfTheProjectWhenNoneIsGiven()
    {
        using App app = new(ProcessLog.One);

        app.Project = CreateProject("First.magic");

        Assert.Equal("Game", app.Name);
    }

    [Fact]
    public void AGivenNameTakesThePlaceOfTheNameOfTheProject()
    {
        using App app = new(ProcessLog.One) { Project = CreateProject("First.magic") };

        app.Name = "my run";

        Assert.Equal("my run", app.Name);
    }

    [Fact]
    public void ExitWaitsForWorkThatMustFinish()
    {
        using App app = new(ProcessLog.One);
        using MustFinish save = new(app, "the save", TimeSpan.FromHours(1));

        app.Exit();

        Assert.False(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void ExitGoesOnWhenTheWorkThatMustFinishEnds()
    {
        using App app = new(ProcessLog.One);
        MustFinish save = new(app, "the save", TimeSpan.FromHours(1));
        app.Exit();

        save.Dispose();

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    private static Project CreateProject(string path) =>
        new()
        {
            Name = "Game",
            Gems = [],
            Path = path,
        };
}
