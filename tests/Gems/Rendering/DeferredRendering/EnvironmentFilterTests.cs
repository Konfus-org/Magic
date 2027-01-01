using System.Linq;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Graph;
using Magic.Testing;
using Xunit;

namespace Magic.DeferredRendering.Tests;

/// <summary>
/// The light of an environment, filtered from a cube of its picture: a map for each level of roughness, and one map for
/// the diffuse light.
/// </summary>
public sealed class EnvironmentFilterTests
{
    private static readonly RenderStage _stage = new(1);

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0.7071f)]
    [InlineData(3, 0.8660f)]
    public void ATexelOfALargerFaceSpansASmallerAngle(int faceSize, float cosine)
    {
        using RenderTestRun run = new();

        float got = new EnvironmentFilter(run.Assets, "Sky", faceSize, hasDiffuse: true).TexelAngleCosine;

        Assert.Equal(cosine, got, tolerance: 0.0001f);
    }

    [Fact]
    public void EachMapHasAPass()
    {
        using RenderTestRun run = new();
        EnvironmentFilter filter = new(run.Assets, "Sky", 4, hasDiffuse: true);

        IReadOnlyList<GpuPass> passes = Render(run, filter, filter.Whole);

        Assert.Equal(
            [
                "Filter environment specular",
                "Filter environment specular",
                "Filter environment specular",
                "Filter environment diffuse",
            ],
            passes.GetNames()
        );
    }

    [Fact]
    public void AFilterWithNoDiffuseLightMakesOnlyTheSpecularMaps()
    {
        using RenderTestRun run = new();
        EnvironmentFilter filter = new(run.Assets, "Probe", 4, hasDiffuse: false);

        IReadOnlyList<GpuPass> passes = Render(run, filter, filter.Whole);

        Assert.DoesNotContain("Filter environment diffuse", passes.GetNames());
    }

    [Fact]
    public void OnlyTheSmallMapsAfterTheMirrorSplitTheirTexels()
    {
        using RenderTestRun run = new();
        EnvironmentFilter filter = new(run.Assets, "Probe", 32, hasDiffuse: false);

        IReadOnlyList<GpuPass> passes = Render(run, filter, [new FilterPart(0, 0, 6), new FilterPart(1, 0, 6)]);

        Assert.Equal(
            ["GenerateRadianceMap", "GenerateRadianceMapSplit"],
            passes.Where(static pass => pass.Shader is not null).Select(static pass => pass.Shader?.Name)
        );
    }

    [Fact]
    public void AMapHasMoreSamplesForARougherSurface()
    {
        using RenderTestRun run = new();
        EnvironmentFilter filter = new(run.Assets, "Probe", 4, hasDiffuse: false);

        IReadOnlyList<GpuPass> passes = Render(run, filter, filter.Whole);

        GpuPass pass = passes.First(static pass => pass.Shader is not null);
        FilteringConstants[] rows = run.Api.GetRows<FilteringConstants>(pass.Constants.X);
        Assert.Equal(
            [(0f, 32u), (0.5f, 128u), (1f, 512u)],
            rows[..3].Select(static row => (row.Roughness, row.SampleCount))
        );
    }

    [Theory]
    [InlineData(64, 1)]
    [InlineData(128, 2)]
    public void AnEnvironmentOfMoreThanSevenLevelsIsDownsampledInTwoPasses(int faceSize, int count)
    {
        using RenderTestRun run = new();
        EnvironmentFilter filter = new(run.Assets, "Sky", faceSize, hasDiffuse: true);

        IReadOnlyList<GpuPass> passes = Render(run, filter, [], isDownsampled: true);

        Assert.Equal(count, passes.GetNames().Length);
    }

    [Theory]
    [InlineData(4, 6, 2)]
    [InlineData(-1, 1, 1)]
    public void APartStaysInsideTheFacesOfItsMap(int firstFace, int faceCount, uint drawn)
    {
        using RenderTestRun run = new();
        EnvironmentFilter filter = new(run.Assets, "Sky", 4, hasDiffuse: true);

        IReadOnlyList<GpuPass> passes = Render(run, filter, [new FilterPart(1, firstFace, faceCount)]);

        Assert.Equal(drawn, Assert.Single(passes, static pass => pass.Shader is not null).LastCommand.Z);
    }

    [Fact]
    public void APartPastTheLastMapRecordsNothing()
    {
        using RenderTestRun run = new();
        EnvironmentFilter filter = new(run.Assets, "Sky", 4, hasDiffuse: true);

        IReadOnlyList<GpuPass> passes = Render(run, filter, [new FilterPart(4, 0, 6)]);

        Assert.Empty(passes.GetNames());
    }

    [Fact]
    public void TheLightIsNotStaleAfterAFrameThatFilteredIt()
    {
        using RenderTestRun run = new();
        EnvironmentFilter filter = new(run.Assets, "Sky", 4, hasDiffuse: true);
        filter.IsLightStale(run.BeginFrame(), run.Graph);
        Render(run, filter, filter.Whole);

        bool isStale = filter.IsLightStale(run.BeginFrame(), run.Graph);

        Assert.False(isStale);
    }

    [Fact]
    public void TheLightIsStaleWhenOneMapWasNotFiltered()
    {
        using RenderTestRun run = new();
        EnvironmentFilter filter = new(run.Assets, "Sky", 4, hasDiffuse: true);
        filter.IsLightStale(run.BeginFrame(), run.Graph);
        Render(run, filter, filter.Whole[..^1]);

        bool isStale = filter.IsLightStale(run.BeginFrame(), run.Graph);

        Assert.True(isStale);
    }

    [Fact]
    public void TheLightIsStaleAfterAFlush()
    {
        using RenderTestRun run = new();
        EnvironmentFilter filter = new(run.Assets, "Sky", 4, hasDiffuse: true);
        filter.IsLightStale(run.BeginFrame(), run.Graph);
        Render(run, filter, filter.Whole);
        run.Flush();

        bool isStale = filter.IsLightStale(run.BeginFrame(), run.Graph);

        Assert.True(isStale);
    }

    [Fact]
    public void AFilterIsNotReadyWhileOneOfItsShadersBuilds()
    {
        using RenderTestRun run = new();
        run.Api.ShaderStates["GenerateIrradianceMap"] = GpuState.Loading;
        EnvironmentFilter filter = new(run.Assets, "Sky", 4, hasDiffuse: true);

        bool isReady = filter.IsReady(run.BeginFrame(), run.Graph);

        Assert.False(isReady);
    }

    [Fact]
    public void AFrameWithNoRoomForTheRowsGivesNoLight()
    {
        using RenderTestRun run = new();
        run.Api.IsUploadFull = true;
        EnvironmentFilter filter = new(run.Assets, "Sky", 4, hasDiffuse: true);

        EnvironmentLight? light = filter.Render(
            run.BeginFrame(),
            run.Graph,
            run.CreateTexture("Cube", new(24, 4)),
            isDownsampled: false,
            filter.Whole,
            _stage
        );

        Assert.Null(light);
    }

    [Fact]
    public void APassThatReadsTheLightRunsAfterTheMapsAreFiltered()
    {
        using RenderTestRun run = new();
        EnvironmentFilter filter = new(run.Assets, "Sky", 4, hasDiffuse: true);
        RenderFrame frame = run.BeginFrame();
        EnvironmentLight? light = filter.Render(
            frame,
            run.Graph,
            run.CreateTexture("Cube", new(24, 4)),
            isDownsampled: false,
            filter.Whole,
            _stage
        );
        run.Graph.Compute("Shade", default, new GpuConstants(0), _stage)
            .Reads(light?.Constants ?? GpuBuffer.None)
            .Dispatch(1);

        IReadOnlyList<GpuPass> passes = run.Present();

        GpuPass diffuse = Assert.Single(passes, static pass => pass.Name == "Filter environment diffuse");
        GpuUse map = Assert.Single(diffuse.Uses.ToArray(), static use => use.Access == GpuAccess.ShaderWrite);
        Assert.True(passes[^1].Reads(new GpuTexture(map.Id)));
    }

    private static IReadOnlyList<GpuPass> Render(
        RenderTestRun run,
        EnvironmentFilter filter,
        ReadOnlySpan<FilterPart> parts,
        bool isDownsampled = false
    )
    {
        filter.Render(run.BeginFrame(), run.Graph, run.CreateTexture("Cube", new(24, 4)), isDownsampled, parts, _stage);

        return run.Present();
    }
}
