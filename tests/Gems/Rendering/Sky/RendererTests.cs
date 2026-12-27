using System.Linq;
using System.Numerics;
using Magic.DeferredRendering;
using Magic.Ecs.Components;
using Magic.Graphics.Api;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;
using SkyComponent = Magic.Ecs.Components.Sky;

namespace Magic.Sky.Tests;

/// <summary>
/// The sky of the world: the picture behind the surfaces, and its light on them, both from the material of the sky and
/// from the sun.
/// </summary>
[Collection<ArchWorlds>]
public sealed class RendererTests
{
    private const ulong SkyShaderId = 1;

    private const ulong MaterialId = 2;

    // The full sun of the engine, in lux.
    private const float FullSun = 120_000;

    [Fact]
    public void AWorldWithNoSkyDrawsNone()
    {
        using StepRun run = CreateRun([]);
        GpuWorld world = run.CreateWorld() with { Frame = run.CreateWorldFrame() };

        new Renderer(run.Assets).RenderSky(run.BeginFrame(), run.Graph, CreateInput(run, world));

        Assert.Empty(run.Present());
    }

    [Fact]
    public void TheColorsOfTheMaterialAreScaledByTheirEnergy()
    {
        using StepRun run = CreateRun(
            new()
            {
                ["skyTopColor"] = new Color(0.1f, 0.2f, 0.3f),
                ["groundBottomColor"] = new Color(0.4f, 0.5f, 0.6f),
                ["skyEnergyMultiplier"] = 2,
                ["groundEnergyMultiplier"] = 3,
            }
        );

        SkyConstants constants = DrawSky(run, CreateWorld(run));

        Assert.Equal(0, (constants.SkyTopColor - new Vector3(0.2f, 0.4f, 0.6f)).Length(), tolerance: 0.001f);
        Assert.Equal(0, (constants.GroundBottomColor - new Vector3(1.2f, 1.5f, 1.8f)).Length(), tolerance: 0.001f);
    }

    [Theory]
    [InlineData(1, 0.5f, 0.5f)]
    [InlineData(0.5f, 1, 0.5f)]
    [InlineData(0, 1, 0)]
    public void TheSkyDarkensWithTheSunAndItsOwnBrightness(float sunShare, float brightness, float share)
    {
        float full = GetLuminance(1, 1);

        float luminance = GetLuminance(sunShare, brightness);

        Assert.Equal(share, luminance / full, tolerance: 0.001f);
    }

    [Fact]
    public void ALightThatIsNoSunHasNoDisc()
    {
        using StepRun run = CreateRun([]);
        GpuWorld world = CreateWorld(run) with
        {
            Sun = CreateSun(FullSun) with { Mode = DirectionalLightMode.Default },
        };

        SkyConstants constants = DrawSky(run, world);

        Assert.Equal(0u, constants.Light0Enabled);
    }

    [Fact]
    public void TheDiscOfTheSunSpreadsItsLightOverItsAngle()
    {
        using StepRun run = CreateRun([]);
        GpuWorld world = CreateWorld(run) with { Sun = CreateSun(1000) with { AngularSize = 0.02f } };

        SkyConstants constants = DrawSky(run, world);

        // A disc with a radius of 0.01 radians has a solid angle of about pi times 0.01 squared.
        Assert.Equal(1000 / (MathF.PI * 0.0001f), constants.Light0Luminance.X, tolerance: 100);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(0, 0)]
    public void ACaptureViewHasNoDiscOfTheSun(int? captureOf, uint drawsDisc)
    {
        using StepRun run = CreateRun([]);
        GpuWorld world = CreateWorld(run);
        Renderer renderer = CreateReady(run, world);
        SkyDrawInputs input = CreateInput(run, world);
        input = input with
        {
            GBuffer = input.GBuffer with { View = input.GBuffer.View with { CaptureOf = captureOf } },
        };

        renderer.RenderSky(run.BeginFrame(), run.Graph, input);

        Assert.Equal(drawsDisc, run.Present().Single(IsSky).Constants.Z);
    }

    [Fact]
    public void AMaterialThatDidNotLoadFailsTheFrame()
    {
        using StepRun run = CreateRun([]);
        GpuWorld world = CreateWorld(run, material: 99);

        RenderFrame frame = SettleFailure(run, world);

        Assert.Equal([(RenderFailureKind.Resource, "The sky was not drawn")], frame.Failures);
    }

    [Fact]
    public void AMaterialOfAnotherShaderFailsTheFrame()
    {
        using StepRun run = CreateRun([], shader: 50);
        GpuWorld world = CreateWorld(run);

        RenderFrame frame = SettleFailure(run, world);

        Assert.Equal([(RenderFailureKind.Pass, "The sky was not drawn")], frame.Failures);
    }

    [Fact]
    public void TheLightOfTheSkyIsNotFilteredAgainWhileNothingChanges()
    {
        using StepRun run = CreateRun([]);
        GpuWorld world = CreateWorld(run);
        Renderer renderer = CreateReady(run, world);

        renderer.RenderSkyLight(run.BeginFrame(), run.Graph, world);

        Assert.DoesNotContain("Render sky cube", run.Present().GetNames());
    }

    [Theory]
    [InlineData(0.001f, false)]
    [InlineData(0.05f, true)]
    public void TheLightOfTheSkyIsFilteredAgainWhenTheSunTurnedATexel(float radians, bool isFiltered)
    {
        using StepRun run = CreateRun([]);
        GpuWorld world = CreateWorld(run);
        Renderer renderer = CreateReady(run, world);

        renderer.RenderSkyLight(
            run.BeginFrame(),
            run.Graph,
            world with
            {
                Sun = CreateSun(FullSun) with
                {
                    DirectionToLight = new Vector3(MathF.Sin(radians), MathF.Cos(radians), 0),
                },
            }
        );

        Assert.Equal(isFiltered, run.Present().GetNames().Contains("Render sky cube"));
    }

    [Fact]
    public void TheLightOfTheSkyIsFilteredAgainWhenItsBrightnessChanged()
    {
        using StepRun run = CreateRun([]);
        GpuWorld world = CreateWorld(run);
        Renderer renderer = CreateReady(run, world);

        renderer.RenderSkyLight(run.BeginFrame(), run.Graph, world with { Sun = CreateSun(FullSun / 2) });

        Assert.Contains("Render sky cube", run.Present().GetNames());
    }

    // A run with the shader of the sky and a material of it that has the params.
    private static StepRun CreateRun(MaterialParamDictionary values, ulong shader = SkyShaderId) =>
        new(
            [
                new TestAsset("ProceduralSky.slang", SkyShaderId, nameof(Shader), "Sky"),
                new TestAsset("Blue.sky", MaterialId, nameof(Material)),
            ],
            ArchEcs.Registration.Register,
            gem =>
                gem.Provides(_ => new FixedImporter<Material>(
                    ".sky",
                    new Material { Shader = new AssetHandle<Shader>(shader), Params = values }
                ))
        );

    private static Sun CreateSun(float lux) => new(Vector3.UnitY, new Vector3(lux), 0.01f, DirectionalLightMode.Sun);

    // A world with the sky of the material under the full sun.
    private static GpuWorld CreateWorld(StepRun run, float brightness = 1, ulong material = MaterialId)
    {
        run.Get<World>()
            .Create([new SkyComponent { Material = new AssetHandle<Material>(material), Brightness = brightness }]);

        return run.CreateWorld() with
        {
            Frame = run.CreateWorldFrame(),
            Sun = CreateSun(FullSun),
        };
    }

    private static SkyDrawInputs CreateInput(StepRun run, in GpuWorld world) =>
        new(run.CreateGBuffer(run.CreateView(new(64, 32))), world);

    private static bool IsSky(GpuPass pass) => pass.Name == "Draw sky";

    // A renderer whose material has loaded, after a frame that filtered the light of the sky.
    private static Renderer CreateReady(StepRun run, GpuWorld world)
    {
        Renderer renderer = new(run.Assets);
        run.UpdateUntil(() =>
        {
            EnvironmentLight? light = renderer.RenderSkyLight(run.BeginFrame(), run.Graph, world);
            run.Present();

            return light is not null;
        });

        return renderer;
    }

    // Draws the sky of the world, and gives the constants of its pass.
    private static SkyConstants DrawSky(StepRun run, in GpuWorld world)
    {
        CreateReady(run, world).RenderSky(run.BeginFrame(), run.Graph, CreateInput(run, world));

        return run.Api.GetConstants<SkyConstants>(run.Present().Single(IsSky));
    }

    // The scale of the sky's light in a world with a part of the full sun.
    private static float GetLuminance(float sunShare, float brightness)
    {
        using StepRun run = CreateRun([]);
        GpuWorld world = CreateWorld(run, brightness) with { Sun = CreateSun(FullSun * sunShare) };

        return DrawSky(run, world).LuminanceMultiplier;
    }

    // The first frame that fails, as the material loads on another thread.
    private static RenderFrame SettleFailure(StepRun run, GpuWorld world)
    {
        Renderer renderer = new(run.Assets);
        RenderFrame frame = default;
        run.UpdateUntil(() =>
        {
            frame = run.BeginFrame();
            renderer.RenderSkyLight(frame, run.Graph, world);

            return !frame.Failures.IsEmpty;
        });

        return frame;
    }
}
