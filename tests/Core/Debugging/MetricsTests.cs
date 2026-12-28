using System.Diagnostics.Metrics;
using Magic.Testing;
using Xunit;
using Metrics = Magic.Debugging.Metrics;

namespace Magic.Tests.Debugging;

/// <summary>
/// The meters of a run.
/// </summary>
public sealed class MetricsTests
{
    [Fact]
    public void ARunHasTheInstrumentsOfItsMeters()
    {
        using TestRun run = new();
        Metrics metrics = run.Get<Metrics>();
        using Meter meter = metrics.CreateMeter("Tests");
        Counter<int> counter = meter.CreateCounter<int>("tests.count");

        bool isHeld = metrics.Has(counter);

        Assert.True(isHeld);
    }

    [Fact]
    public void ARunDoesNotHaveTheInstrumentsOfAMeterThatItDidNotMake()
    {
        using TestRun run = new();
        using Meter meter = new("Tests");
        Counter<int> counter = meter.CreateCounter<int>("tests.count");

        bool isHeld = run.Get<Metrics>().Has(counter);

        Assert.False(isHeld);
    }
}
