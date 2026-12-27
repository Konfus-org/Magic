using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;
using SkyComponent = Magic.Ecs.Components.Sky;

namespace Magic.Sky.Tests;

/// <summary>
/// The state of the sky, as the CLI shows it.
/// </summary>
[Collection<ArchWorlds>]
public sealed class SkyStateTests
{
    [Fact]
    public void ASunInTheWorldIsTheSunOfTheSky()
    {
        using StepRun run = new(ArchEcs.Registration.Register);
        run.Get<World>()
            .Create([
                CreateLookingDown(),
                new DirectionalLight
                {
                    Color = new Color(1, 0.5f, 0.25f),
                    Intensity = 100,
                    Mode = DirectionalLightMode.Sun,
                },
            ]);

        SunLight sun = new SkyState(run.Get<IEcs>()).Sun;

        Assert.Equal((new Vector3(100, 50, 25), DirectionalLightMode.Sun), (sun.Illuminance, sun.Mode));
    }

    [Fact]
    public void TheDirectionOfTheSunIsToTheLight()
    {
        using StepRun run = new(ArchEcs.Registration.Register);
        run.Get<World>().Create([CreateLookingDown(), new DirectionalLight { Mode = DirectionalLightMode.Sun }]);

        SunLight sun = new SkyState(run.Get<IEcs>()).Sun;

        Assert.Equal(0, (sun.DirectionToLight - Vector3.UnitY).Length(), tolerance: 0.001f);
    }

    [Fact]
    public void AWorldWithNoSunHasASkyWithNoLight()
    {
        using StepRun run = new(ArchEcs.Registration.Register);

        SunLight sun = new SkyState(run.Get<IEcs>()).Sun;

        Assert.Equal(new SunLight(Vector3.Zero, Vector3.Zero, DirectionalLightMode.Default), sun);
    }

    [Fact]
    public void TheBrightnessIsThatOfTheSkyOfTheWorld()
    {
        using StepRun run = new(ArchEcs.Registration.Register);
        run.Get<World>().Create([new SkyComponent { Brightness = 0.25f }]);

        float brightness = new SkyState(run.Get<IEcs>()).Brightness;

        Assert.Equal(0.25f, brightness);
    }

    // The place of a light that shines straight down.
    private static Transform CreateLookingDown() =>
        new() { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2) };
}
