using System.Numerics;
using Magic.Resources.Components;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// How much a volume counts at a point.
/// </summary>
public sealed class VolumeTests
{
    [Fact]
    public void WhatHasNoVolumeCountsEverywhere()
    {
        float weight = Volume.GetWeight(null, new Transform(), new Vector3(100, 0, 0));

        Assert.Equal(1, weight);
    }

    [Fact]
    public void AVolumeWithNoPlaceCountsNowhere()
    {
        float weight = Volume.GetWeight(new Volume(), null, Vector3.Zero);

        Assert.Equal(0, weight);
    }

    [Theory]
    [InlineData(1.9f, 1)]
    [InlineData(2.1f, 0)]
    public void ABoxCountsOnlyInside(float x, float expected)
    {
        Transform placed = new() { Position = new Vector3(1, 0, 0), Scale = new Vector3(2) };

        float weight = Volume.GetWeight(new Volume(), placed, new Vector3(x, 0.9f, 0.9f));

        Assert.Equal(expected, weight);
    }

    [Theory]
    [InlineData(0.5f, 1)]
    [InlineData(0.9f, 0)]
    public void ASphereDoesNotCountInTheCornersOfItsBox(float place, float expected)
    {
        Volume volume = new() { Shape = VolumeShape.Sphere };
        Transform placed = new() { Scale = new Vector3(2) };

        float weight = Volume.GetWeight(volume, placed, new Vector3(place));

        Assert.Equal(expected, weight);
    }

    [Theory]
    [InlineData(VolumeShape.Box)]
    [InlineData(VolumeShape.Sphere)]
    public void AVolumeCountsMoreWithTheDepthInItsBlendDistance(VolumeShape shape)
    {
        Volume volume = new() { Shape = shape, BlendDistance = 2 };
        Transform placed = new() { Scale = new Vector3(8) };

        // The surface is 4 from the center, so the point is 1 deep.
        float weight = Volume.GetWeight(volume, placed, new Vector3(3, 0, 0));

        Assert.Equal(0.5f, weight);
    }

    [Fact]
    public void ABoxTurnsWithItsTransform()
    {
        Transform placed = new()
        {
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2),
            Scale = new Vector3(2, 2, 10),
        };

        // The long side is along Z before the turn, and along X after it.
        float weight = Volume.GetWeight(new Volume(), placed, new Vector3(4, 0, 0));

        Assert.Equal(1, weight);
    }

    [Fact]
    public void AVolumeWithAFlatSideCountsNowhere()
    {
        Transform placed = new() { Scale = new Vector3(2, 0, 2) };

        float weight = Volume.GetWeight(new Volume(), placed, Vector3.Zero);

        Assert.Equal(0, weight);
    }
}
