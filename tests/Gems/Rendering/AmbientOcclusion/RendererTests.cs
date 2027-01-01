using System.Drawing;
using System.Linq;
using Magic.Graphics.Api;
using Magic.Testing;
using Xunit;

namespace Magic.AmbientOcclusion.Tests;

/// <summary>
/// The ambient occlusion of a view: the constants that the shaders of CACAO read, and the sizes of its passes, which run
/// at half the size of the view.
/// </summary>
public sealed class RendererTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ARadiusThatIsNotOverZeroTakesTheLeastOne(float radius)
    {
        CacaoConstants constants = Render(new AmbientOcclusionSettings { Radius = radius }, new(64, 32));

        Assert.Equal(-100, constants.NegRecEffectRadius, tolerance: 0.01f);
    }

    [Theory]
    [InlineData(10, 1)]
    [InlineData(15, 0.5f)]
    [InlineData(20, 0)]
    public void TheOcclusionFadesFromTheStartToTheEndOfTheSetting(float distance, float strength)
    {
        CacaoConstants constants = Render(
            new AmbientOcclusionSettings { FadeOutFrom = 10, FadeOutTo = 20 },
            new(64, 32)
        );

        Assert.Equal(strength, (distance * constants.EffectFadeOutMul) + constants.EffectFadeOutAdd, 0.001f);
    }

    [Fact]
    public void AFadeThatEndsBeforeItStartsStaysAFade()
    {
        CacaoConstants constants = Render(
            new AmbientOcclusionSettings { FadeOutFrom = 10, FadeOutTo = 5 },
            new(64, 32)
        );

        // It ends one centimeter after its start.
        Assert.Equal(-100, constants.EffectFadeOutMul, tolerance: 0.1f);
    }

    [Theory]
    [InlineData(64, 32, 16, 8)]
    [InlineData(65, 33, 17, 9)]
    [InlineData(67, 35, 17, 9)]
    public void ALayerIsAQuarterOfTheViewRoundedUp(int width, int height, uint layerWidth, uint layerHeight)
    {
        CacaoConstants constants = Render(new AmbientOcclusionSettings(), new(width, height));

        Assert.Equal((layerWidth, layerHeight), (constants.LayerWidth, constants.LayerHeight));
    }

    [Fact]
    public void TheLayersStandAMultipleOf8PixelsApart()
    {
        CacaoConstants constants = Render(new AmbientOcclusionSettings(), new(65, 33));

        Assert.Equal((24u, 16u), (constants.LayerStrideX, constants.LayerStrideY));
    }

    [Fact]
    public void ACaptureViewHasNoOcclusion()
    {
        using RenderTestRun run = new();
        Renderer renderer = new(new AmbientOcclusionSettings(), run.Assets);

        renderer.RenderOcclusion(
            run.BeginFrame(),
            run.Graph,
            run.CreateGBuffer(run.CreateView(new(64, 32)) with { CaptureOf = 0 })
        );

        Assert.Empty(run.Present());
    }

    [Fact]
    public void AViewHasNoOcclusionWhileAShaderBuilds()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["EdgeSensitiveBlur2"] = GpuState.Loading;
        Renderer renderer = new(new AmbientOcclusionSettings(), run.Assets);

        renderer.RenderOcclusion(run.BeginFrame(), run.Graph, run.CreateGBuffer(run.CreateView(new(64, 32))));

        Assert.Empty(run.Present());
    }

    [Fact]
    public void TheOcclusionOfThePassesGoesToTheSurfaces()
    {
        using RenderTestRun run = new();
        Renderer renderer = new(new AmbientOcclusionSettings(), run.Assets);

        renderer.RenderOcclusion(run.BeginFrame(), run.Graph, run.CreateGBuffer(run.CreateView(new(64, 32))));

        GpuPass[] passes = [.. run.Present().Where(static pass => pass.Shader is not null)];
        CacaoConstants constants = run.Api.GetConstants<CacaoConstants>(passes[0]);
        Assert.True(passes[^1].Reads(constants.Output));
    }

    // The constants of the frame of a view of the size.
    private static CacaoConstants Render(AmbientOcclusionSettings settings, Size size)
    {
        using RenderTestRun run = new();
        Renderer renderer = new(settings, run.Assets);
        renderer.RenderOcclusion(run.BeginFrame(), run.Graph, run.CreateGBuffer(run.CreateView(size)));

        return run.Api.GetConstants<CacaoConstants>(
            run.Present().Single(static pass => pass.Name == "Prepare CACAO depths")
        );
    }
}
