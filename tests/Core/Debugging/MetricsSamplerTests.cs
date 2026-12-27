using Magic.Testing;
using Xunit;
using MetricsSampler = Magic.Debugging.MetricsSampler;

namespace Magic.Tests.Debugging;

/// <summary>
/// The metrics sampler of a run sums up what its own run measures, and nothing of another run in the process.
/// </summary>
public sealed class MetricsSamplerTests
{
    [Fact]
    public void ARunMeasuresItsOwnHooks()
    {
        using TestRun run = new();

        List<string> lines = MeasureHooks(run, run);

        // Core has update hooks of its own, and so has its CLI.
        Assert.Collection(
            lines,
            line => Assert.Contains("CLI Update", line, StringComparison.Ordinal),
            line => Assert.Contains("Core Update", line, StringComparison.Ordinal)
        );
    }

    [Fact]
    public void ARunDoesNotMeasureTheHooksOfAnotherRun()
    {
        using TestRun run = new();
        using TestRun other = new();

        List<string> lines = MeasureHooks(run, other);

        Assert.Empty(lines);
    }

    // What the sampler of measured prints of the hooks in the second in which updated runs a frame.
    private static List<string> MeasureHooks(TestRun measured, TestRun updated)
    {
        TimeSpan second = TimeSpan.FromSeconds(1);
        Task<List<string>> lines = measured.Get<MetricsSampler>().SampleAsync("hook", second, CancellationToken.None);
        updated.Update(updated.CreateNextFrame());
        measured.Time.Advance(second);

        return measured.Wait(lines);
    }
}
