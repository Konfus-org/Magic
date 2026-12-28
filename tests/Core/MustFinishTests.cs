using Magic.Testing;
using Xunit;

namespace Magic.Tests;

/// <summary>
/// Work that an exit waits for, up to a time limit.
/// </summary>
public sealed class MustFinishTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(3601)]
    public void ALimitThatIsNotBetweenZeroAndAnHourIsRefused(int seconds)
    {
        using TestRun run = new();
        AppProcess process = run.Get<AppProcess>();

        MustFinish Create() => new(process, "the save", TimeSpan.FromSeconds(seconds));

        Assert.Throws<ArgumentOutOfRangeException>(Create);
    }

    [Fact]
    public void ASecondDisposeDoesNotEndTheWaitForOtherWork()
    {
        using TestRun run = new();
        AppProcess process = run.Get<AppProcess>();
        using MustFinish other = new(process, "the bake", TimeSpan.FromMinutes(1));
        MustFinish save = new(process, "the save", TimeSpan.FromMinutes(1));
        process.Exit();
        save.Dispose();

        save.Dispose();

        Assert.False(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheExitGoesOnWhenTheLimitPasses()
    {
        using TestRun run = new();
        AppProcess process = run.Get<AppProcess>();
        using MustFinish save = new(process, "the save", TimeSpan.FromSeconds(5));
        process.Exit();

        run.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.True(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheExitDoesNotGoOnBeforeTheLimitPasses()
    {
        using TestRun run = new();
        AppProcess process = run.Get<AppProcess>();
        using MustFinish save = new(process, "the save", TimeSpan.FromSeconds(5));
        process.Exit();

        run.Time.Advance(TimeSpan.FromSeconds(4));

        Assert.False(process.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void AnExitThatDoesNotWaitAnyLongerWarnsWithTheNameOfTheWork()
    {
        using TestRun run = new();
        AppProcess process = run.Get<AppProcess>();
        using MustFinish save = new(process, "the save", TimeSpan.FromSeconds(5));
        process.Exit();

        run.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Contains("the save", Assert.Single(run.Logged.Warnings), StringComparison.Ordinal);
    }
}
