using Magic.Resources.Components;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// How far a point light reaches.
/// </summary>
public sealed class PointLightTests
{
    [Theory]
    [InlineData(3, 3)]
    [InlineData(0, 10)]
    public void ALightReachesAsFarAsItsRangeOrItsIntensity(float range, float expected)
    {
        PointLight light = new() { Intensity = SpotLight.FaintestLux * 100, Range = range };

        float reach = light.Reach;

        Assert.Equal(expected, reach, 0.001f);
    }
}
