using System.Diagnostics.Metrics;
using Magic.Debugging;
using Magic.Testing;
using Xunit;
using Assert = Xunit.Assert;

namespace Magic.Tests.Debugging;

/// <summary>
/// A histogram that times work.
/// </summary>
public sealed class HistogramExtensionsTests
{
    [Fact]
    public void RecordSinceRecordsTheSecondsSinceTheStart()
    {
        FakeTime time = new();
        List<double> recorded = [];
        using Meter meter = new("Tests");
        Histogram<double> timer = meter.CreateHistogram<double>("tests.duration");
        using MeterListener listener = Listen(timer, recorded);
        long start = timer.Start(time);
        time.Advance(TimeSpan.FromSeconds(2));

        timer.RecordSince(start, time);

        Assert.Equal([2], recorded);
    }

    [Fact]
    public void WorkThatStartedWhileNothingListenedIsNotRecorded()
    {
        FakeTime time = new();
        List<double> recorded = [];
        using Meter meter = new("Tests");
        Histogram<double> timer = meter.CreateHistogram<double>("tests.duration");
        long start = timer.Start(time);
        using MeterListener listener = Listen(timer, recorded);

        timer.RecordSince(start, time);

        Assert.Empty(recorded);
    }

    // Keeps each value that the timer records.
    private static MeterListener Listen(Histogram<double> timer, List<double> recorded)
    {
        MeterListener listener = new();
        listener.SetMeasurementEventCallback<double>((_, value, _, _) => recorded.Add(value));
        listener.EnableMeasurementEvents(timer);

        return listener;
    }
}
