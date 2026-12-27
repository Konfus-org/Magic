using System.Diagnostics.Metrics;
using Magic.Testing;
using Xunit;
using Metrics = Magic.Debugging.Metrics;

namespace Magic.DebugTools.Tests;

/// <summary>
/// What the meter of the frame rate reads from the instruments of a run. The clock stands still until a test moves it.
/// </summary>
public sealed class FrameMeterTests
{
    private const long Gigabyte = 1024 * 1024 * 1024;

    [Fact]
    public void TheFrameRateIsTheFramesOverTheTimeSinceTheMeterWasMade()
    {
        using TestRun run = new();
        using Meter meter = run.Get<Metrics>().CreateMeter("Test");
        Histogram<double> frames = meter.CreateHistogram<double>(Metrics.RenderFrameDuration);
        using FrameMeter frameMeter = new(run.Get<Metrics>(), run.Time);
        RecordFrames(frames, 0.01, 0.03, 0.02);
        run.Time.Advance(TimeSpan.FromSeconds(0.5));

        string line = frameMeter.ReadLine();

        Assert.Contains("FPS: 6 ", line, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFrameTimeIsTheMeanOfTheFrames()
    {
        using TestRun run = new();
        using Meter meter = run.Get<Metrics>().CreateMeter("Test");
        Histogram<double> frames = meter.CreateHistogram<double>(Metrics.RenderFrameDuration);
        using FrameMeter frameMeter = new(run.Get<Metrics>(), run.Time);
        RecordFrames(frames, 0.01, 0.03, 0.02);
        run.Time.Advance(TimeSpan.FromSeconds(0.5));

        string line = frameMeter.ReadLine();

        Assert.Contains("(20.0 ms)", line, StringComparison.Ordinal);
    }

    [Fact]
    public void AReadStartsTheCountAgain()
    {
        using TestRun run = new();
        using Meter meter = run.Get<Metrics>().CreateMeter("Test");
        Histogram<double> frames = meter.CreateHistogram<double>(Metrics.RenderFrameDuration);
        using FrameMeter frameMeter = new(run.Get<Metrics>(), run.Time);
        RecordFrames(frames, 0.01, 0.03, 0.02);
        run.Time.Advance(TimeSpan.FromSeconds(1));
        frameMeter.ReadLine();
        RecordFrames(frames, 0.05);
        run.Time.Advance(TimeSpan.FromSeconds(0.5));

        string line = frameMeter.ReadLine();

        Assert.Contains("FPS: 2 (50.0 ms)", line, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFramesOfAnotherRunAreNotCounted()
    {
        using TestRun run = new();
        using TestRun other = new();
        using Meter meter = other.Get<Metrics>().CreateMeter("Test");
        Histogram<double> frames = meter.CreateHistogram<double>(Metrics.RenderFrameDuration);
        using FrameMeter frameMeter = new(run.Get<Metrics>(), run.Time);
        RecordFrames(frames, 0.01);
        run.Time.Advance(TimeSpan.FromSeconds(1));

        string line = frameMeter.ReadLine();

        Assert.Contains("FPS: 0 ", line, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMemoryThatAPlatformGemGivesWinsOverTheWorkingSet()
    {
        using TestRun run = new();
        using Meter meter = run.Get<Metrics>().CreateMeter("Test");
        meter.CreateObservableGauge("test.process.memory.usage", static () => 5000 * Gigabyte);
        using FrameMeter frameMeter = new(run.Get<Metrics>(), run.Time);

        string line = frameMeter.ReadLine();

        Assert.Contains("RAM 5000.0 GB", line, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMemoryOfTheProcessIsItsWorkingSetWithNoPlatformGem()
    {
        using TestRun run = new();
        using FrameMeter frameMeter = new(run.Get<Metrics>(), run.Time);
        using Meter meter = run.Get<Metrics>().CreateMeter("Test");

        // The gauge has the name of the one of .NET. It is made last, so it is read last, and its value stays.
        meter.CreateObservableGauge("dotnet.process.memory.working_set", static () => 5000 * Gigabyte);

        string line = frameMeter.ReadLine();

        Assert.Contains("RAM 5000.0 GB", line, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMemoryOfTheGpuIsWhatItsProviderGives()
    {
        using TestRun run = new();
        using Meter meter = run.Get<Metrics>().CreateMeter("Test");
        meter.CreateObservableGauge("test.gpu.memory.usage", static () => 3 * Gigabyte / 2);
        using FrameMeter frameMeter = new(run.Get<Metrics>(), run.Time);

        string line = frameMeter.ReadLine();

        Assert.Contains("GPU 1.5 GB", line, StringComparison.Ordinal);
    }

    [Fact]
    public void WithNoGpuProviderTheLineNamesNoGpu()
    {
        using TestRun run = new();
        using FrameMeter frameMeter = new(run.Get<Metrics>(), run.Time);

        string line = frameMeter.ReadLine();

        Assert.DoesNotContain("GPU", line, StringComparison.Ordinal);
    }

    private static void RecordFrames(Histogram<double> frames, params ReadOnlySpan<double> durationsSec)
    {
        foreach (double durationSec in durationsSec)
        {
            frames.Record(durationSec);
        }
    }
}
