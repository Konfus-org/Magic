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
        AppProcess process = run.Get<AppProcess>();
        Project project = GetProject(process);
        process.Restart();

        bool isNext = Run.IsNext(process, project, run.Get<Log>());

        Assert.True(isNext);
    }

    [Fact]
    public void AProjectIsNotNextWhenAnotherOneOpens()
    {
        using TestRun run = new();
        AppProcess process = run.Get<AppProcess>();
        Project project = GetProject(process);
        process.Project = project with { Path = "Other/Other.magic" };

        bool isNext = Run.IsNext(process, project, run.Get<Log>());

        Assert.False(isNext);
    }

    [Fact]
    public void NoProjectIsNextAfterAnExit()
    {
        using TestRun run = new();
        AppProcess process = run.Get<AppProcess>();
        process.Exit();

        bool isNext = Run.IsNext(process, GetProject(process), run.Get<Log>());

        Assert.False(isNext);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AnErrorStopsTheNextRunOnlyWhenErrorsAreFatal(bool isFatal, bool expected)
    {
        using TestRun run = new();
        AppProcess process = run.Get<AppProcess>();
        Log log = run.Get<Log>();
        log.IsErrorFatal = isFatal;
        log.Error("A lamp broke.");

        bool isNext = Run.IsNext(process, GetProject(process), log);

        Assert.Equal(expected, isNext);
    }

    private static Project GetProject(AppProcess process) =>
        process.Project ?? throw new InvalidOperationException("The run has no project.");
}
