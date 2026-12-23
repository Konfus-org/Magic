using Xunit;

namespace Magic.Host.Tests;

/// <summary>
/// The fixed steps of a frame: one for each step length that the simulation owes, up to the limit of a frame. What
/// is less than a step waits, and what is past the limit is dropped.
/// </summary>
public sealed class FixedStepsTests
{
    [Fact]
    public void AFrameTakesAStepForEachStepLengthThatItOwes()
    {
        FixedSteps steps = new(stepSec: 0.25, maxSteps: 8);

        steps.Owe(0.5);

        Assert.Equal(2, CountSteps(steps));
    }

    [Fact]
    public void WhatIsLessThanAStepWaitsForTheNextFrame()
    {
        FixedSteps steps = new(stepSec: 0.25, maxSteps: 8);
        steps.Owe(0.125);
        CountSteps(steps);

        steps.Owe(0.125);

        Assert.Equal(1, CountSteps(steps));
    }

    [Fact]
    public void AFrameTakesNoMoreStepsThanTheLimit()
    {
        FixedSteps steps = new(stepSec: 0.25, maxSteps: 2);

        steps.Owe(2);

        Assert.Equal(2, CountSteps(steps));
    }

    [Fact]
    public void WhatIsOwedPastTheLimitIsDropped()
    {
        FixedSteps steps = new(stepSec: 0.25, maxSteps: 2);
        steps.Owe(2);
        CountSteps(steps);

        steps.Owe(0.25);

        Assert.Equal(1, CountSteps(steps));
    }

    [Fact]
    public void EachStepMovesTheTimeOfTheSimulationByOneStep()
    {
        FixedSteps steps = new(stepSec: 0.25, maxSteps: 8);
        steps.Owe(0.5);

        CountSteps(steps);

        Assert.Equal(0.5, steps.Sec);
    }

    // Takes each step that the frame has, as the main loop does, and gives how many there were.
    private static int CountSteps(FixedSteps steps)
    {
        int count = 0;
        while (steps.TryStep())
        {
            count++;
        }

        return count;
    }
}
