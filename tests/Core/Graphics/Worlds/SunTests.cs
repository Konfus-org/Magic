using System.Linq;
using System.Numerics;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Resources.Components;
using Xunit;

namespace Magic.Tests.Graphics.Worlds;

/// <summary>
/// The one directional light of the world that shines: the sun by day, the moon by night, or else the first light.
/// </summary>
public sealed class SunTests
{
    [Fact]
    public void AWorldWithNoLightHasNoSun()
    {
        Sun? sun = Sun.Pick([]);

        Assert.Null(sun);
    }

    [Theory]
    [InlineData(30, DirectionalLightMode.Sun)]
    [InlineData(-7, DirectionalLightMode.Sun)]
    [InlineData(-9, DirectionalLightMode.Moon)]
    public void TheMoonTakesOverWhenTheSunIsDeepUnderTheHorizon(float elevation, DirectionalLightMode mode)
    {
        Sun? sun = Sun.Pick([
            CreateLight(DirectionalLightMode.Default, 40),
            CreateLight(DirectionalLightMode.Moon, 20),
            CreateLight(DirectionalLightMode.Sun, elevation),
        ]);

        Assert.Equal(mode, sun?.Mode);
    }

    [Fact]
    public void ALightAloneShinesWhenTheSunAndTheMoonAreDown()
    {
        Sun? sun = Sun.Pick([
            CreateLight(DirectionalLightMode.Sun, -30),
            CreateLight(DirectionalLightMode.Moon, -1),
            CreateLight(DirectionalLightMode.Default, 40),
        ]);

        Assert.Equal(DirectionalLightMode.Default, sun?.Mode);
    }

    [Fact]
    public void TheIlluminanceIsTheColorTimesTheIntensity()
    {
        Sun? sun = Sun.Pick([CreateLight(DirectionalLightMode.Sun, 30)]);

        Assert.Equal(new Vector3(100, 50, 25), sun?.Illuminance);
    }

    [Fact]
    public void ALightUnderTheHorizonGivesNoLight()
    {
        Sun? sun = Sun.Pick([CreateLight(DirectionalLightMode.Sun, -5)]);

        Assert.Equal(Vector3.Zero, sun?.Illuminance);
    }

    [Fact]
    public void TheDirectionIsToTheLight()
    {
        Sun? sun = Sun.Pick([CreateLight(DirectionalLightMode.Sun, 90)]);

        Assert.Equal(0, ((sun?.DirectionToLight ?? default) - Vector3.UnitY).Length(), tolerance: 0.0001f);
    }

    [Fact]
    public void TheScaleOfTheLightMakesItsDiscLarger()
    {
        (Transform transform, DirectionalLight light) = CreateLight(DirectionalLightMode.Sun, 30);
        float size = Sun.Pick([(transform, light)])?.AngularSize ?? 0;

        Sun? sun = Sun.Pick([(transform with { Scale = new Vector3(3) }, light)]);

        Assert.Equal(size * 3, sun?.AngularSize ?? 0, tolerance: 0.0001f);
    }

    [Fact]
    public void GreenIsBrighterThanRedAndRedThanBlue()
    {
        float[] luminances =
        [
            Sun.GetLuminance(Vector3.UnitZ),
            Sun.GetLuminance(Vector3.UnitX),
            Sun.GetLuminance(Vector3.UnitY),
        ];

        Assert.Equal([.. luminances.Order()], luminances);
    }

    [Fact]
    public void TheLuminanceOfWhiteIsItsOwnValue()
    {
        float luminance = Sun.GetLuminance(new Vector3(3));

        Assert.Equal(3, luminance, tolerance: 0.0001f);
    }

    // A light that stands some degrees over the horizon.
    private static (Transform Transform, DirectionalLight Light) CreateLight(
        DirectionalLightMode mode,
        float elevation
    ) =>
        (
            new Transform { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, elevation * MathF.PI / 180) },
            new DirectionalLight
            {
                Color = new Color(1, 0.5f, 0.25f),
                Intensity = 100,
                Mode = mode,
            }
        );
}
