using System.Numerics;
using Magic.Resources.Components;
using Xunit;

namespace Magic.PostProcessing.Tests;

/// <summary>
/// The space of a volume, as a view and its pixels test it.
/// </summary>
public sealed class PostVolumeTests
{
    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(1, 1, 0)]
    public void AVolumeWithNoSizeOnOneAxisIsNone(float x, float y, float z)
    {
        Transform transform = new() { Scale = new Vector3(x, y, z) };

        PostVolume? volume = PostVolume.Create(new Volume(), transform);

        Assert.Null(volume);
    }

    [Fact]
    public void AVolumeWithNoPlaceIsNone()
    {
        PostVolume? volume = PostVolume.Create(new Volume(), null);

        Assert.Null(volume);
    }

    [Fact]
    public void EffectsWithNoVolumeApplyEverywhere()
    {
        PostVolume? volume = PostVolume.Create(null, null);

        Assert.Equal(1f, volume?.GetWeight(new Vector3(1e6f, 0, 0)));
    }

    [Fact]
    public void EffectsWithNoVolumeAreUnderEachVolume()
    {
        PostVolume? volume = PostVolume.Create(null, null);

        Assert.True(volume?.Priority < -1_000_000);
    }

    [Fact]
    public void TheSphereOfABoxHoldsItsCorners()
    {
        Transform transform = new() { Position = new Vector3(1, 2, 3), Scale = new Vector3(2, -4, 4) };

        PostVolume? volume = PostVolume.Create(new Volume(), transform);

        Assert.Equal(new Vector4(1, 2, 3, 3), volume?.Sphere);
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(4.5f, 0.5f)]
    [InlineData(5, 0)]
    public void TheWeightFallsOverTheBlendDistanceToTheBorder(float x, float weight)
    {
        Transform transform = new() { Scale = new Vector3(10, 10, 10) };
        PostVolume? volume = PostVolume.Create(new Volume { BlendDistance = 1 }, transform);

        float? got = volume?.GetWeight(new Vector3(x, 0, 0));

        Assert.Equal(weight, got);
    }

    [Fact]
    public void TheRowsOfAVolumeTurnAPlaceOfTheWorldToItsOwnAxes()
    {
        // A quarter of a turn about +Y moves the X axis of the volume to -Z.
        Transform transform = new()
        {
            Position = new Vector3(5, 0, 0),
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2),
        };

        GpuVolume row = GpuVolume.Create(transform, new Volume());

        Vector4 place = new(5, 0, -3, 1);
        Vector3 local = new(
            Vector4.Dot(row.LocalFromWorldRow0, place),
            Vector4.Dot(row.LocalFromWorldRow1, place),
            Vector4.Dot(row.LocalFromWorldRow2, place)
        );
        Assert.Equal(0, (local - new Vector3(3, 0, 0)).Length(), tolerance: 0.001f);
    }

    [Fact]
    public void TheRowOfAVolumeHoldsHalfItsSizeAndItsBlendDistance()
    {
        Transform transform = new() { Scale = new Vector3(2, -4, 6) };

        GpuVolume row = GpuVolume.Create(transform, new Volume { BlendDistance = 0.5f });

        Assert.Equal(new Vector4(1, 2, 3, 0.5f), row.HalfSizeAndBlend);
    }
}
