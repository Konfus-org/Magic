using Magic.Testing;
using Xunit;
using MetricsLog = Magic.Debugging.MetricsLog;

namespace Magic.Tests.Debugging;

/// <summary>
/// The metrics log of a run sums up what its own run measures, and nothing of another run in the process.
/// </summary>
public sealed class MetricsLogTests
{
    [Fact]
    public void ARunMeasuresItsOwnHooks()
    {
        using TestRun run = new();

        List<string> lines = MeasureHooks(run, run);

        Assert.Single(lines);
    }

    [Fact]
    public void ARunDoesNotMeasureTheHooksOfAnotherRun()
    {
        using TestRun run = new();
        using TestRun other = new();

        List<string> lines = MeasureHooks(run, other);

        Assert.Empty(lines);
    }

    // What the log of measured prints of the hooks in the second in which updated runs a frame.
    private static List<string> MeasureHooks(TestRun measured, TestRun updated)
    {
        TimeSpan second = TimeSpan.FromSeconds(1);
        Task<List<string>> lines = measured.Get<MetricsLog>().SampleAsync("hook", second, CancellationToken.None);
        updated.Update(updated.CreateNextFrame());
        measured.Time.Advance(second);

        return measured.Wait(lines);
    }
}
