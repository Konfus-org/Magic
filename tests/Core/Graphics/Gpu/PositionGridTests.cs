using System.Numerics;
using Magic.Graphics.Gpu;
using Xunit;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The grid that the positions of a mesh snap to.
/// </summary>
/// <remarks>
/// The grid holds the box of the mesh, and its center is on the grid. Each position in the box has a count of steps
/// that fits in 16 bits.
/// </remarks>
public sealed class PositionGridTests
{
    [Fact]
    public void TheGridHoldsTheBoxThatItFits()
    {
        Vector3 center = new(10.25f, -4.75f, 0.125f);
        Vector3 halfExtents = new(2, 30, 0.5f);

        PositionGrid grid = PositionGrid.Fit(center, halfExtents);

        Assert.Equal(center - halfExtents, Vector3.Max(center - halfExtents, grid.Center - grid.HalfExtents));
        Assert.Equal(center + halfExtents, Vector3.Min(center + halfExtents, grid.Center + grid.HalfExtents));
    }

    [Fact]
    public void TheCenterOfTheGridIsAWholeCountOfSteps()
    {
        PositionGrid grid = PositionGrid.Fit(new Vector3(10.25f, -4.75f, 0.125f), new Vector3(2, 30, 0.5f));

        Vector3 steps = grid.Center / grid.Steps;

        Assert.Equal(new Vector3(MathF.Round(steps.X), MathF.Round(steps.Y), MathF.Round(steps.Z)), steps);
    }

    [Theory]
    [InlineData(16_383, 0.5f)]
    [InlineData(16_384, 1)]
    [InlineData(32_766, 1)]
    [InlineData(32_767, 2)]
    [InlineData(65_532, 2)]
    [InlineData(65_533, 4)]
    public void TheStepDoublesWhenTheBoxIsWiderThanItsCounts(float half, float step)
    {
        float got = PositionGrid.GetStep(half, reach: half);

        Assert.Equal(step, got);
    }

    [Theory]
    [InlineData(1 << 22, 1)]
    [InlineData(1 << 23, 2)]
    [InlineData(1 << 24, 4)]
    public void AStepIsNoFinerThanTheFloatsAtTheFarthestCoordinate(float reach, float step)
    {
        float got = PositionGrid.GetStep(half: 1, reach);

        Assert.Equal(step, got);
    }

    [Fact]
    public void PositionsOneStepApartGetCountsOneApart()
    {
        uint here = PositionGrid.GetCount(value: 4, center: 4, step: 0.25f);

        uint next = PositionGrid.GetCount(value: 4.25f, center: 4, step: 0.25f);

        Assert.Equal(here + 1, next);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void EachFaceOfTheBoxGetsACountInsideTheRange(int side)
    {
        PositionGrid grid = PositionGrid.Fit(new Vector3(10.25f, 0, 0), new Vector3(2, 1, 1));

        uint count = PositionGrid.GetCount(grid.Center.X + (side * grid.HalfExtents.X), grid.Center.X, grid.Steps.X);

        Assert.InRange(count, 1u, ushort.MaxValue - 1u);
    }

    [Fact]
    public void APositionFarOutsideTheGridGetsTheLastCount()
    {
        uint count = PositionGrid.GetCount(value: 100_000, center: 0, step: 0.25f);

        Assert.Equal(ushort.MaxValue, count);
    }
}
