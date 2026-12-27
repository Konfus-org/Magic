using System.Linq;
using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.DeferredRendering.Tests;

/// <summary>
/// The rows of the world's lights: the point lights first, then the spot lights, then the rect lights.
/// </summary>
/// <remarks>
/// Only the first lights of each kind that cast shadows have a map, so only their rows say that they cast shadows. The
/// rect lights count as point lights.
/// </remarks>
[Collection<ArchWorlds>]
public sealed class LightRowsTests
{
    [Fact]
    public void APointLightPastTheCountOfMapsCastsNoShadow()
    {
        GpuLight[] rows = Fill(
            new LightShadowSettings { MaxPointMaps = 1 },
            [new Transform(), new PointLight()],
            [new Transform(), new PointLight()]
        );

        Assert.Equal([true, false], rows.Select(static row => row.CastsShadows));
    }

    [Fact]
    public void ASpotLightPastTheCountOfMapsCastsNoShadow()
    {
        GpuLight[] rows = Fill(
            new LightShadowSettings { MaxSpotMaps = 1 },
            [new Transform(), new SpotLight()],
            [new Transform(), new SpotLight()]
        );

        Assert.Equal([true, false], rows.Select(static row => row.CastsShadows));
    }

    [Fact]
    public void ARectLightTakesAMapOfThePointLights()
    {
        GpuLight[] rows = Fill(
            new LightShadowSettings { MaxPointMaps = 1 },
            [new Transform(), new RectLight()],
            [new Transform(), new PointLight()]
        );

        Assert.Equal([true, false], rows.Select(static row => row.CastsShadows));
    }

    [Fact]
    public void AShadowlessLightTakesNoMap()
    {
        GpuLight[] rows = Fill(
            new LightShadowSettings { MaxPointMaps = 1 },
            [new Transform(), new PointLight { IsShadowless = true }],
            [new Transform(), new PointLight()]
        );

        Assert.Equal([false, true], rows.Select(static row => row.CastsShadows));
    }

    [Fact]
    public void TheRectLightsAreTheLastRows()
    {
        GpuLight[] rows = Fill(
            new LightShadowSettings(),
            [new Transform(), new RectLight()],
            [new Transform(), new SpotLight()],
            [new Transform(), new PointLight()]
        );

        Assert.Equal([false, false, true], rows.Select(static row => row.IsRect));
    }

    [Theory]
    [InlineData(0, -1, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0.6f, -0.8f, 0)]
    [InlineData(0, 0.6f, -0.8f)]
    public void TheRowOfASpotLightGivesItsDirection(float x, float y, float z)
    {
        Vector3 direction = new(x, y, z);
        Transform transform = new() { Rotation = CreateRotationTo(direction) };

        GpuLight[] rows = Fill(new LightShadowSettings(), [transform, new SpotLight()]);

        Assert.Equal(0, (rows[0].Direction - direction).Length(), tolerance: 0.001f);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(100)]
    public void TheRowOfASpotLightGivesItsOuterAngle(float degrees)
    {
        GpuLight[] rows = Fill(new LightShadowSettings(), [new Transform(), new SpotLight { OuterAngle = degrees }]);

        Assert.Equal(degrees * MathF.PI / 180, rows[0].OuterAngle, tolerance: 0.001f);
    }

    [Fact]
    public void ALargerRectLightOfOneIntensityIsDimmerForEachSquareMeter()
    {
        Transform doubled = new() { Scale = new Vector3(2, 1, 1) };

        GpuLight[] rows = Fill(
            new LightShadowSettings(),
            [
                doubled,
                new RectLight
                {
                    Intensity = 120,
                    Width = 2,
                    Height = 3,
                },
            ]
        );

        Assert.Equal(10, rows[0].ColorInverseSquareRange.X, tolerance: 0.001f);
    }

    [Fact]
    public void ARectLightWithNoAreaGivesNoLight()
    {
        GpuLight[] rows = Fill(new LightShadowSettings(), [new Transform(), new RectLight { Width = 0 }]);

        Assert.Equal(0, rows[0].ColorInverseSquareRange.X);
    }

    // The rows of a world with an entity for each of the lists of components.
    private static GpuLight[] Fill(LightShadowSettings settings, params ReadOnlySpan<IComponent[]> lights)
    {
        using StepRun run = new(ArchEcs.Registration.Register);
        foreach (IComponent[] light in lights)
        {
            run.Get<World>().Create(light);
        }

        GpuLight[] rows = [];

        return LightRows.Fill(ref rows, run.CreateWorldFrame(), settings).ToArray();
    }

    // A rotation that turns +Z to the direction.
    private static Quaternion CreateRotationTo(Vector3 direction)
    {
        Vector3 axis = Vector3.Cross(Vector3.UnitZ, direction);

        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(direction.Z));
    }
}
