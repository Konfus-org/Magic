using System.Linq;
using System.Numerics;
using Magic.DeferredRendering;
using Magic.Graphics.Views;
using Xunit;

namespace Magic.ShadowMaps.Tests;

/// <summary>
/// The views that a light draws its shadow maps from.
/// </summary>
public sealed class LightViewsTests
{
    private static readonly Vector3 _light = new(1, 2, 3);

    [Theory]
    [InlineData(5, 1, -2)]
    [InlineData(-5, 1, 2)]
    [InlineData(1, 5, 2)]
    [InlineData(1, -5, -2)]
    [InlineData(-1, 2, 5)]
    [InlineData(1, -2, -5)]
    public void EachPlaceAroundAPointLightIsInOneFace(float x, float y, float z)
    {
        Vector3 place = _light + new Vector3(x, y, z);

        int faces = Enumerable
            .Range(0, CubeFaces.Count)
            .Count(face => IsSeen(LightViews.CreateCubeFaceView(_light, face), place));

        Assert.Equal(1, faces);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, -1)]
    [InlineData(1, 0)]
    [InlineData(-1, 0)]
    public void ASpotViewSeesTheConeOfItsLight(float x, float z)
    {
        GpuLight spot = CreateSpot(new Vector3(x, 0, z), angle: 0.5f);
        // A place 0.4 radians above the axis of the light.
        Vector3 place = _light + new Vector3(x, MathF.Tan(0.4f), z);

        bool isSeen = IsSeen(LightViews.CreateSpotView(spot), place);

        Assert.True(isSeen);
    }

    [Fact]
    public void ASpotViewDoesNotSeePastTheConeOfItsLight()
    {
        GpuLight spot = CreateSpot(Vector3.UnitX, angle: 0.5f);
        Vector3 place = _light + new Vector3(1, MathF.Tan(0.6f), 0);

        bool isSeen = IsSeen(LightViews.CreateSpotView(spot), place);

        Assert.False(isSeen);
    }

    private static GpuLight CreateSpot(Vector3 direction, float angle) =>
        new()
        {
            PositionRadius = new Vector4(_light, 0),
            LightCustomData = new Vector4(direction.X, direction.Z, 0, 0),
            SpotLightTanAngle = MathF.Tan(angle),
        };

    private static bool IsSeen((Matrix4x4 ViewFromWorld, Matrix4x4 ClipFromView) view, Vector3 place)
    {
        Vector4 clip = Vector4.Transform(new Vector4(place, 1), view.ViewFromWorld * view.ClipFromView);

        return clip.W > 0 && MathF.Abs(clip.X) <= clip.W && MathF.Abs(clip.Y) <= clip.W;
    }
}
