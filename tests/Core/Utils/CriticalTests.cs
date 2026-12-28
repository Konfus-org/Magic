using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Utils;

/// <summary>
/// Work that an exit waits for, up to a time limit.
/// </summary>
public sealed class CriticalTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(3601)]
    public void ALimitThatIsNotBetweenZeroAndAnHourIsRefused(int seconds)
    {
        using TestRun run = new();
        App app = run.Get<App>();

        Critical Create() => new(app, "the save", TimeSpan.FromSeconds(seconds));

        Assert.Throws<ArgumentOutOfRangeException>(Create);
    }

    [Fact]
    public void ASecondDisposeDoesNotEndTheWaitForOtherWork()
    {
        using TestRun run = new();
        App app = run.Get<App>();
        using Critical other = new(app, "the bake", TimeSpan.FromMinutes(1));
        Critical save = new(app, "the save", TimeSpan.FromMinutes(1));
        app.Exit();
        save.Dispose();

        save.Dispose();

        Assert.False(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheExitGoesOnWhenTheLimitPasses()
    {
        using TestRun run = new();
        App app = run.Get<App>();
        using Critical save = new(app, "the save", TimeSpan.FromSeconds(5));
        app.Exit();

        run.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.True(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void TheExitDoesNotGoOnBeforeTheLimitPasses()
    {
        using TestRun run = new();
        App app = run.Get<App>();
        using Critical save = new(app, "the save", TimeSpan.FromSeconds(5));
        app.Exit();

        run.Time.Advance(TimeSpan.FromSeconds(4));

        Assert.False(app.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void AnExitThatDoesNotWaitAnyLongerWarnsWithTheNameOfTheWork()
    {
        using TestRun run = new();
        App app = run.Get<App>();
        using Critical save = new(app, "the save", TimeSpan.FromSeconds(5));
        app.Exit();

        run.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Contains("the save", Assert.Single(run.Logged.Warnings), StringComparison.Ordinal);
    }
}
