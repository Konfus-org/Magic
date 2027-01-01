using Magic.Resources.Components;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// How far a spot light reaches, and where it starts to fade.
/// </summary>
public sealed class SpotLightTests
{
    [Fact]
    public void ALightReachesAsFarAsItsRange()
    {
        SpotLight light = new() { Intensity = 8, Range = 3 };

        float reach = light.Reach;

        Assert.Equal(3, reach);
    }

    [Fact]
    public void ALightWithNoRangeReachesToWhereItsIntensityIsTheFaintest()
    {
        SpotLight light = new() { Intensity = SpotLight.FaintestLux * 100, Range = 0 };

        float reach = light.Reach;

        Assert.Equal(10, reach, 0.001f);
    }

    [Fact]
    public void ANegativeIntensityReachesNowhere()
    {
        float reach = SpotLight.GetReach(-1);

        Assert.Equal(0, reach);
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(12, 12)]
    public void ALightFadesFromItsInnerAngleOrFromThreeQuartersOfItsOuterAngle(float inner, float expected)
    {
        SpotLight light = new() { OuterAngle = 40, InnerAngle = inner };

        float angle = light.FadeAngle;

        Assert.Equal(expected, angle);
    }
}
