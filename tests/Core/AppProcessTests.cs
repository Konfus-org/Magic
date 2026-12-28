using Magic.Projects;
using Magic.Testing;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests;

/// <summary>
/// The run of a process ends on an exit, a restart, a new project and a new mode.
/// </summary>
/// <remarks>
/// The next run gets a new lifetime, unless the process exits. An exit waits for the work that must finish.
/// </remarks>
public sealed class AppProcessTests
{
    [Fact]
    public void ExitEndsTheRun()
    {
        using AppProcess process = CreateProcess();

        process.Exit();

        Assert.True(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void RestartEndsTheRun()
    {
        using AppProcess process = CreateProcess();

        process.Restart();

        Assert.True(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void RestartDoesNotEndTheProcess()
    {
        using AppProcess process = CreateProcess();

        process.Restart();

        Assert.False(process.IsExiting);
    }

    [Fact]
    public void TheRunAfterARestartHasANewLifetime()
    {
        using AppProcess process = CreateProcess();
        process.Restart();

        process.Start();

        Assert.False(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheRunAfterAnExitIsEnded()
    {
        using AppProcess process = CreateProcess();
        process.Exit();

        process.Start();

        Assert.True(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void ANewProjectEndsTheRun()
    {
        using AppProcess process = CreateProcess();

        process.Project = CreateProject("First.magic");

        Assert.True(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheSameProjectFileDoesNotEndTheRun()
    {
        using AppProcess process = CreateProcess();
        process.Project = CreateProject("First.magic");
        process.Start();

        process.Project = CreateProject("First.magic");

        Assert.False(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void ANewModeEndsTheRun()
    {
        using AppProcess process = CreateProcess();

        process.IsHeadless = true;

        Assert.True(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheNameIsTheNameOfTheProjectWhenNoneIsGiven()
    {
        using AppProcess process = CreateProcess();

        process.Project = CreateProject("First.magic");

        Assert.Equal("Game", process.Name);
    }

    [Fact]
    public void AGivenNameTakesThePlaceOfTheNameOfTheProject()
    {
        using AppProcess process = CreateProcess();
        process.Project = CreateProject("First.magic");

        process.Name = "my run";

        Assert.Equal("my run", process.Name);
    }

    [Fact]
    public void ExitWaitsForWorkThatMustFinish()
    {
        using AppProcess process = CreateProcess();
        using MustFinish save = new(process, "the save", TimeSpan.FromHours(1));

        process.Exit();

        Assert.False(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void ExitGoesOnWhenTheWorkThatMustFinishEnds()
    {
        using AppProcess process = CreateProcess();
        MustFinish save = new(process, "the save", TimeSpan.FromHours(1));
        process.Exit();

        save.Dispose();

        Assert.True(process.Lifetime.IsCancellationRequested);
    }

    // The clock stands still, so no time limit of the exit passes.
    private static AppProcess CreateProcess() => new(new FakeTime(), _ => { }, new Log(new FakeTime()));

    private static Project CreateProject(string path) =>
        new()
        {
            Name = "Game",
            Gems = [],
            Path = path,
        };
}
