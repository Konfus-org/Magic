using System.Numerics;
using Xunit;

namespace Magic.DeferredRendering.Tests;

/// <summary>
/// The rows of the probes, which a feature compares to see if what it made from them is stale.
/// </summary>
public sealed class GpuReflectionProbesTests
{
    [Fact]
    public void RowsWithTheSameProbesAreEqual()
    {
        GpuReflectionProbes probes = Create(center: 3);

        bool isEqual = probes == Create(center: 3);

        Assert.True(isEqual);
    }

    [Fact]
    public void AChangeOfTheLastProbeMakesTheRowsNotEqual()
    {
        GpuReflectionProbes probes = Create(center: 3);

        bool isEqual = probes == Create(center: 4);

        Assert.False(isEqual);
    }

    [Fact]
    public void EqualRowsHaveOneHash()
    {
        GpuReflectionProbes probes = Create(center: 3);

        int hash = probes.GetHashCode();

        Assert.Equal(Create(center: 3).GetHashCode(), hash);
    }

    // The rows of the probes, whose last one has its center at the X.
    private static GpuReflectionProbes Create(float center)
    {
        GpuReflectionProbes probes = default;
        probes[GpuReflectionProbes.MaxCount - 1] = new GpuReflectionProbe { Center = new Vector3(center, 0, 0) };

        return probes;
    }
}
