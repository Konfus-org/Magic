using System.Globalization;
using System.Linq;
using System.Numerics;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.ProceduralSky.Tests;

/// <summary>
/// The sky of the world: the picture behind the surfaces, and its light on them, both from the material of the sky and
/// from the sun.
/// </summary>
public sealed class RendererTests
{
    private const ulong SkyShaderId = 1;

    private const ulong MaterialId = 2;

    // The full sun of the engine, in lux.
    private const float FullSun = 120_000;

    [Fact]
    public void AWorldWithNoSkyDrawsNone()
    {
        using RenderTestRun run = CreateRun([]);
        GpuWorld world = run.CreateWorld() with { Frame = run.CreateWorldFrame() };

        new Renderer(run.Assets).RenderSky(run.BeginFrame(), run.Graph, CreateInput(run, world));

        Assert.Empty(run.Present());
    }

    [Fact]
    public void TheColorsOfTheMaterialAreScaledByTheirEnergy()
    {
        using RenderTestRun run = CreateRun(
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
        using RenderTestRun run = CreateRun([]);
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
        using RenderTestRun run = CreateRun([]);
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
        using RenderTestRun run = CreateRun([]);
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
        using RenderTestRun run = CreateRun([]);
        GpuWorld world = CreateWorld(run, material: 99);

        RenderFrame frame = SettleFailure(run, world);

        Assert.Equal([(RenderFailureKind.Resource, "The sky was not drawn")], frame.Failures);
    }

    [Fact]
    public void AMaterialOfAnotherShaderFailsTheFrame()
    {
        using RenderTestRun run = CreateRun([], shader: 50);
        GpuWorld world = CreateWorld(run);

        RenderFrame frame = SettleFailure(run, world);

        Assert.Equal([(RenderFailureKind.Pass, "The sky was not drawn")], frame.Failures);
    }

    [Fact]
    public void TheLightOfTheSkyIsNotFilteredAgainWhileNothingChanges()
    {
        using RenderTestRun run = CreateRun([]);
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
        using RenderTestRun run = CreateRun([]);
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
        using RenderTestRun run = CreateRun([]);
        GpuWorld world = CreateWorld(run);
        Renderer renderer = CreateReady(run, world);

        renderer.RenderSkyLight(run.BeginFrame(), run.Graph, world with { Sun = CreateSun(FullSun / 2) });

        Assert.Contains("Render sky cube", run.Present().GetNames());
    }

    [Fact]
    public void AMaterialWhoseFileChangedDrawsTheSkyWithItsNewParams()
    {
        using RenderTestRun run = CreateRunOfFiles();
        GpuWorld world = CreateWorld(run);
        Renderer renderer = CreateReady(run, world);
        run.WriteAsset<Material>("Blue.sky", MaterialId, "3");

        run.UpdateUntil(() => DrawSky(run, renderer, world).Exposure != 2);

        Assert.Equal(3, DrawSky(run, renderer, world).Exposure);
    }

    [Fact]
    public void AMaterialWhoseFileChangedFiltersTheLightOfTheSkyAgain()
    {
        using RenderTestRun run = CreateRunOfFiles();
        GpuWorld world = CreateWorld(run);
        Renderer renderer = CreateReady(run, world);
        run.WriteAsset<Material>("Blue.sky", MaterialId, "3");
        run.UpdateUntil(() => DrawSky(run, renderer, world).Exposure == 3);

        renderer.RenderSkyLight(run.BeginFrame(), run.Graph, world);

        Assert.Contains("Render sky cube", run.Present().GetNames());
    }

    [Fact]
    public void AMaterialWhoseFileIsGoneStaysInUse()
    {
        using RenderTestRun run = CreateRunOfFiles();
        GpuWorld world = CreateWorld(run);
        Renderer renderer = CreateReady(run, world);
        run.DeleteAsset("Blue.sky");

        // The assets remember a load that failed, so the ask of the renderer fails too in one of its frames.
        Task<Result<Material>> load = run.Assets.LoadAsync(
            new AssetHandle<Material>(MaterialId),
            null,
            TestContext.Current.CancellationToken
        );
        run.UpdateUntil(() => load.IsCompleted);
        DrawSky(run, renderer, world);

        SkyConstants constants = DrawSky(run, renderer, world);

        Assert.Equal(2, constants.Exposure);
    }

    [Fact]
    public void AMaterialWhoseFileComesAfterItFailedDrawsTheSky()
    {
        using RenderTestRun run = CreateRunOfFiles();
        GpuWorld world = CreateWorld(run, material: 99);
        Renderer renderer = new(run.Assets);
        SettleFailure(run, renderer, world);
        run.WriteAsset<Material>("Late.sky", 99, "4");

        Settle(run, renderer, world);

        Assert.Equal(4, DrawSky(run, renderer, world).Exposure);
    }

    // A run with the shader of the sky and a material of it whose file holds its energy, which is 2.
    private static RenderTestRun CreateRunOfFiles() =>
        new(
            [
                new TestAsset("ProceduralSky.slang", SkyShaderId, nameof(Shader), Gem: "ProceduralSky"),
                new TestAsset("Blue.sky", MaterialId, nameof(Material), "2"),
            ],
            FakeEcs.Register,
            static gem =>
                gem.Provides(static _ => new TextImporter<Material>(
                    ".sky",
                    static text =>
                        Result.Success(
                            new Material
                            {
                                Shader = new AssetHandle<Shader>(SkyShaderId),
                                Params = new()
                                {
                                    ["energyMultiplier"] = float.Parse(text, CultureInfo.InvariantCulture),
                                },
                            }
                        )
                ))
        );

    // A run with the shader of the sky and a material of it that has the params.
    private static RenderTestRun CreateRun(MaterialParamDictionary values, ulong shader = SkyShaderId) =>
        new(
            [
                new TestAsset("ProceduralSky.slang", SkyShaderId, nameof(Shader), Gem: "ProceduralSky"),
                new TestAsset("Blue.sky", MaterialId, nameof(Material)),
            ],
            FakeEcs.Register,
            gem =>
                gem.Provides(_ => new FixedImporter<Material>(
                    ".sky",
                    new Material { Shader = new AssetHandle<Shader>(shader), Params = values }
                ))
        );

    private static Sun CreateSun(float lux) => new(Vector3.UnitY, new Vector3(lux), 0.01f, DirectionalLightMode.Sun);

    // A world with the sky of the material under the full sun.
    private static GpuWorld CreateWorld(RenderTestRun run, float brightness = 1, ulong material = MaterialId)
    {
        run.Get<World>()
            .Entities.Create([new Sky { Material = new AssetHandle<Material>(material), Brightness = brightness }]);

        return run.CreateWorld() with
        {
            Frame = run.CreateWorldFrame(),
            Sun = CreateSun(FullSun),
        };
    }

    private static SkyDrawInputs CreateInput(RenderTestRun run, in GpuWorld world) =>
        new(run.CreateGBuffer(run.CreateView(new(64, 32))), world);

    private static bool IsSky(GpuPass pass) => pass.Name == "Draw sky";

    // A renderer whose material has loaded, after a frame that filtered the light of the sky.
    private static Renderer CreateReady(RenderTestRun run, GpuWorld world)
    {
        Renderer renderer = new(run.Assets);
        Settle(run, renderer, world);

        return renderer;
    }

    // Runs frames until the light of the sky is there.
    private static void Settle(RenderTestRun run, Renderer renderer, GpuWorld world) =>
        run.UpdateUntil(() =>
        {
            EnvironmentLight? light = renderer.RenderSkyLight(run.BeginFrame(), run.Graph, world);
            run.Present();

            return light is not null;
        });

    // Draws the sky of the world, and gives the constants of its pass.
    private static SkyConstants DrawSky(RenderTestRun run, in GpuWorld world) =>
        DrawSky(run, CreateReady(run, world), world);

    private static SkyConstants DrawSky(RenderTestRun run, Renderer renderer, in GpuWorld world)
    {
        renderer.RenderSky(run.BeginFrame(), run.Graph, CreateInput(run, world));

        return run.Api.GetConstants<SkyConstants>(run.Present().Single(IsSky));
    }

    // The scale of the sky's light in a world with a part of the full sun.
    private static float GetLuminance(float sunShare, float brightness)
    {
        using RenderTestRun run = CreateRun([]);
        GpuWorld world = CreateWorld(run, brightness) with { Sun = CreateSun(FullSun * sunShare) };

        return DrawSky(run, world).LuminanceMultiplier;
    }

    // The first frame that fails, as the material loads on another thread.
    private static RenderFrame SettleFailure(RenderTestRun run, GpuWorld world) =>
        SettleFailure(run, new Renderer(run.Assets), world);

    private static RenderFrame SettleFailure(RenderTestRun run, Renderer renderer, GpuWorld world)
    {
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
