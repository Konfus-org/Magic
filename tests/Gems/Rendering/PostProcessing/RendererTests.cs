using System.Collections.Immutable;
using System.Linq;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.PostProcessing.Tests;

/// <summary>
/// The post effects of a view, from its lit picture to the picture for the display: the pixel effects, the eye's
/// adaptation, the bloom and the tonemap.
/// </summary>
public sealed class RendererTests
{
    private const ulong BloomId = 11;

    private const ulong AutoExposureId = 12;

    // The initializers of both effects, which the fake GPU gives for each struct: an auto exposure from 1 to 2 stops,
    // and a bloom with the threshold 4.
    private static readonly float[] _defaults = [1, 2, 0.5f, 1, 4, 0.5f, 1.5f];

    [Fact]
    public void ThePictureForTheDisplayIsWhatTheTonemapWrites()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);

        Picture? picture = Render(run, renderer, CreateInput(run));

        Assert.True(run.GetPass("Tonemap").Writes(picture?.Display ?? default));
    }

    [Fact]
    public void ThePictureForTheDisplayHasTheOutputSizeOfTheView()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        PostInputs input = CreateInput(run);
        input = input with { View = input.View with { View = input.View.View with { OutputSize = new(100, 50) } } };

        Picture? picture = Render(run, renderer, input);

        TextureDescription display = run.Api.GetDescription(picture?.Display ?? default);
        Assert.Equal((100, 50), (display.Width, display.Height));
    }

    [Fact]
    public void ACaptureViewKeepsItsLight()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        PostInputs input = CreateInput(run);
        input = input with { View = input.View with { View = input.View.View with { CaptureOf = 0 } } };

        Picture? picture = Render(run, renderer, input);

        Assert.Null(picture);
    }

    [Theory]
    [InlineData("ComputeAverage")]
    [InlineData("UpsampleBloom")]
    [InlineData("Tonemap")]
    public void NoEffectRunsWhileAShaderBuilds(string shader)
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        run.Api.ShaderStates[shader] = GpuState.Loading;

        Render(run, renderer, CreateInput(run));

        Assert.Empty(run.Api.Passes.GetNames());
    }

    [Fact]
    public void ABloomThatFailedLeavesTheOtherEffects()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        run.Api.ShaderStates["DownsampleBloom"] = GpuState.Failed;

        Render(run, renderer, CreateInput(run));

        Assert.Equal(["Compute exposure histogram", "Compute exposure average", "Tonemap"], run.Api.Passes.GetNames());
    }

    [Fact]
    public void AnAutoExposureThatFailedLeavesTheTonemap()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        run.Api.ShaderStates["ComputeHistogram"] = GpuState.Failed;

        Render(run, renderer, CreateInput(run));

        string[] names = run.Api.Passes.GetNames();
        Assert.DoesNotContain("Compute exposure average", names);
        Assert.Contains("Tonemap", names);
    }

    [Theory]
    [InlineData("ComputeAverage", "Auto exposure was not applied")]
    [InlineData("UpsampleBloom", "Bloom was not drawn")]
    [InlineData("Tonemap", "The tonemap was not applied")]
    public void AnEffectThatFailedFailsTheFrame(string shader, string failure)
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        run.Api.ShaderStates[shader] = GpuState.Failed;
        RenderFrame frame = run.BeginFrame();

        renderer.RenderEffects(frame, run.Graph, CreateInput(run));

        Assert.Equal([(RenderFailureKind.Shader, failure)], frame.Failures);
    }

    [Fact]
    public void AnEffectWhoseParamsDoNotFitFailsTheFrame()
    {
        using RenderTestRun run = CreateRun();
        run.Compiler.Fields["AutoExposureEffect"] = [new ShaderField("MinEv", 0, 4, string.Empty)];
        Renderer renderer = new(run.Assets, run.Materials);
        RenderFrame frame = default;

        run.UpdateUntil(() =>
        {
            frame = run.BeginFrame();
            run.UpdateMaterials(frame);
            renderer.RenderEffects(frame, run.Graph, CreateInput(run));
            run.Present();

            return !frame.Failures.IsEmpty;
        });

        Assert.Equal([(RenderFailureKind.Shader, "The post effects were not applied")], frame.Failures);
    }

    [Fact]
    public void APictureForTheDisplayStaysAsItIs()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        PostInputs input = CreateInput(run);
        Picture shown = input.Picture with { Display = input.Picture.Hdr, Mode = OutputMode.RawValue };

        Picture? picture = Render(run, renderer, input with { Picture = shown });

        Assert.Equal(shown, picture);
    }

    [Fact]
    public void TheEyeAdaptsWhileADebugViewShows()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        PostInputs input = CreateInput(run);

        Render(run, renderer, input with { Picture = input.Picture with { Display = input.Picture.Hdr } });

        Assert.Equal(["Compute exposure histogram", "Compute exposure average"], run.Api.Passes.GetNames());
    }

    [Fact]
    public void TheExposureOfANewViewStartsInTheLimits()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);

        Render(run, renderer, CreateInput(run), view: 1);

        Assert.Equal(1, run.Api.GetRows<float>(GetExposure(run).Id)[0]);
    }

    [Fact]
    public void TheExposureGoesOnFromTheFrameBefore()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);

        Render(run, renderer, CreateInput(run));

        GpuBuffer exposure = GetExposure(run);
        Assert.DoesNotContain(run.Api.Passes, pass => pass.Has(exposure, GpuAccess.CopyDestination));
    }

    [Fact]
    public void TheExposureStartsAgainAfterAFlush()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        Render(run, renderer, CreateInput(run));
        run.Flush();

        Render(run, renderer, CreateInput(run));

        GpuBuffer exposure = GetExposure(run);
        Assert.Contains(run.Api.Passes, pass => pass.Has(exposure, GpuAccess.CopyDestination));
    }

    [Fact]
    public void AVolumeMovesTheValuesOfAnEffectByItsWeight()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        ViewCameraEffects effects = new(
            run.CreateBuffer("Params"),
            [new CameraEffect(new ShaderTypeArgument(new AssetHandle<Shader>(BloomId), "BloomEffect"), false, 0.5f, 0)],
            [.. MemoryMarshal.AsBytes([1, 2, 0.5f, 1, 8, 0.5f])]
        );

        Render(run, renderer, CreateInput(run, effects));

        BloomConstants constants = run.Api.GetConstants<BloomConstants>(run.GetPass("Downsample bloom first"));
        Assert.Equal(6, constants.ThresholdPrecomputations.X);
    }

    [Fact]
    public void EachPixelEffectReadsThePictureOfTheOneBefore()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        PostInputs input = CreateInput(run, CreatePixelEffects(run, "Fog", "Rain", "Snow"));

        Render(run, renderer, input);

        GpuPass[] passes = [.. run.Api.Passes.Where(static pass => pass.Name == "Apply pixel effect")];
        ApplyPixelEffectConstants[] rows = run.Api.GetRows<ApplyPixelEffectConstants>(passes[0].Constants.X);
        Assert.Equal([input.Picture.Hdr, rows[0].Output, rows[1].Output], rows[..3].Select(static row => row.Source));
    }

    [Fact]
    public void TheTonemapReadsThePictureOfTheLastPixelEffect()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);

        Render(run, renderer, CreateInput(run, CreatePixelEffects(run, "Fog", "Rain")));

        GpuPass last = run.Api.Passes.Last(static pass => pass.Name == "Apply pixel effect");
        TonemapConstants constants = run.Api.GetConstants<TonemapConstants>(run.GetPass("Tonemap"));
        Assert.True(last.Writes(constants.Source));
    }

    [Fact]
    public void ACameraEffectHasNoPass()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        ViewCameraEffects effects = new(
            run.CreateBuffer("Params"),
            [new CameraEffect(new ShaderTypeArgument(new AssetHandle<Shader>(20), "Fog"), false, 1, 0)],
            [0, 0, 0, 0]
        );

        Render(run, renderer, CreateInput(run, effects));

        Assert.DoesNotContain("Apply pixel effect", run.Api.Passes.GetNames());
    }

    [Fact]
    public void APixelEffectThatFailedIsLeftOut()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        run.Api.ShaderStates["ApplyPixelEffect"] = GpuState.Failed;
        PostInputs input = CreateInput(run, CreatePixelEffects(run, "Fog"));

        Render(run, renderer, input);

        TonemapConstants constants = run.Api.GetConstants<TonemapConstants>(run.GetPass("Tonemap"));
        Assert.Equal(input.Picture.Hdr, constants.Source);
    }

    [Fact]
    public void APixelEffectThatFailedIsNamed()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = CreateReady(run);
        run.Api.ShaderStates["ApplyPixelEffect"] = GpuState.Failed;
        RenderFrame frame = run.BeginFrame();

        renderer.RenderEffects(frame, run.Graph, CreateInput(run, CreatePixelEffects(run, "Fog")));

        Assert.Equal([(RenderFailureKind.Shader, "The pixel effect Fog was not applied")], frame.Failures);
    }

    // A run whose gem has the two effects with values of their own and the table of the tonemap.
    private static RenderTestRun CreateRun()
    {
        const string Gem = "PostProcessing";
        ImmutableArray<TestAsset> assets =
        [
            new("BloomEffect.slang", BloomId, nameof(Shader), Gem: Gem),
            new("AutoExposureEffect.slang", AutoExposureId, nameof(Shader), Gem: Gem),
            new("Luts/AgX-default_contrast.ktx2", 13, nameof(LookupTable), Gem: Gem),
        ];
        RenderTestRun run = new(
            assets,
            static gem =>
                gem.Asset<LookupTable>()
                    .Provides(static _ => new FixedImporter<LookupTable>(
                        ".ktx2",
                        new LookupTable
                        {
                            Size = 1,
                            Depth = 1,
                            Texels = new byte[8],
                        }
                    ))
        );
        run.Api.ReadBackBytes = MemoryMarshal.AsBytes(_defaults).ToArray();
        ImmutableArray<ShaderField> fields = [new ShaderField("Values", 0, 28, string.Empty)];
        run.Compiler.Fields["BloomEffect"] = fields;
        run.Compiler.Fields["AutoExposureEffect"] = fields;

        return run;
    }

    // A renderer whose table and whose effects have loaded, after a frame of the view 0 with each effect.
    private static Renderer CreateReady(RenderTestRun run)
    {
        Renderer renderer = new(run.Assets, run.Materials);
        PostInputs input = CreateInput(run);
        run.UpdateUntil(() => Render(run, renderer, input) is not null);

        return renderer;
    }

    private static PostInputs CreateInput(RenderTestRun run, ViewCameraEffects effects = default) =>
        new(
            new CameraView
            {
                View = run.CreateView(new(64, 32)),
                CameraEffects = effects,
                PointEffects = default,
            },
            new Picture(run.CreateTexture("Lit", new(64, 32)), new(64, 32))
        );

    private static ViewCameraEffects CreatePixelEffects(RenderTestRun run, params ReadOnlySpan<string> names)
    {
        List<CameraEffect> effects = [];
        foreach (string name in names)
        {
            effects.Add(new CameraEffect(new ShaderTypeArgument(new AssetHandle<Shader>(20), name), true, 1, 0));
        }

        return new ViewCameraEffects(run.CreateBuffer("Params"), effects, [0, 0, 0, 0]);
    }

    // Renders and presents a frame of the view, whose passes the GPU keeps.
    private static Picture? Render(RenderTestRun run, Renderer renderer, in PostInputs input, int view = 0)
    {
        RenderFrame frame = run.BeginFrame(view: view);
        run.UpdateMaterials(frame);
        Picture? picture = renderer.RenderEffects(frame, run.Graph, input);
        run.Present();

        return picture;
    }

    private static GpuBuffer GetExposure(RenderTestRun run) =>
        run.Api.GetConstants<TonemapConstants>(run.GetPass("Tonemap")).Exposure;
}
