using System.Linq;
using Magic.Graphics.Api;
using Magic.Graphics.Steps;
using Magic.Testing;
using Xunit;

namespace Magic.DeferredRendering.Tests;

/// <summary>
/// A lookup table on the GPU, which loads when it is made and goes on the GPU at the first ask after that.
/// </summary>
public sealed class GpuLookupTableTests
{
    private static readonly byte[] _texels = [.. Enumerable.Range(0, 32).Select(static i => (byte)i)];

    [Fact]
    public void ATableThatLoadedHasItsTexelsOnTheGpu()
    {
        using StepRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/Sizes.lut");

        GpuTexture? texture = Settle(run, table);

        Assert.Equal(_texels, run.Api.GetPixels(texture ?? default));
    }

    [Fact]
    public void ATableHasTheSizeAndTheDepthOfItsAsset()
    {
        using StepRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/Sizes.lut");

        GpuTexture? texture = Settle(run, table);

        TextureDescription description = run.Api.GetDescription(texture ?? default);
        Assert.Equal((2, 2, 1), (description.Width, description.Height, description.Depth));
    }

    [Fact]
    public void ATableOnTheGpuIsNotUploadedAgain()
    {
        using StepRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/Sizes.lut");
        Settle(run, table);
        table.Get(run.BeginFrame(), run.Graph);

        IReadOnlyList<GpuPass> passes = run.Present();

        Assert.Empty(passes);
    }

    [Fact]
    public void ATableThatDidNotLoadFailsTheFrameWithItsFailure()
    {
        using StepRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/None.lut");
        RenderFrame frame = default;

        run.UpdateUntil(() =>
        {
            frame = run.BeginFrame();
            table.Get(frame, run.Graph);

            return !frame.Failures.IsEmpty;
        });

        Assert.Equal([(RenderFailureKind.Resource, "There is no light")], frame.Failures);
    }

    [Fact]
    public void ATableWithNoRoomInTheUploadRingIsNotThere()
    {
        using StepRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/Sizes.lut");
        run.Api.IsUploadFull = true;
        RenderFrame frame = default;
        GpuTexture? texture = null;

        run.UpdateUntil(() =>
        {
            frame = run.BeginFrame();
            texture = table.Get(frame, run.Graph);

            return !frame.Failures.IsEmpty;
        });

        Assert.Null(texture);
    }

    // A run whose project holds a table of one slice of 2 x 2 texels.
    private static StepRun CreateRun() =>
        new(
            [new TestAsset("Sizes.lut", 7, nameof(LookupTable))],
            static gem =>
                gem.Asset<LookupTable>()
                    .Provides(static _ => new FixedImporter<LookupTable>(
                        ".lut",
                        new LookupTable
                        {
                            Size = 2,
                            Depth = 1,
                            Texels = _texels,
                        }
                    ))
        );

    private static GpuLookupTable Create(StepRun run, string path) =>
        new(run.Assets, path, new ResourceHandle<GpuTexture>("Table"), "There is no light");

    // Asks for the table in each frame until it is there. A worker loads the file, so the load has no frame in which
    // it must arrive.
    private static GpuTexture? Settle(StepRun run, GpuLookupTable table)
    {
        GpuTexture? texture = null;
        run.UpdateUntil(() =>
        {
            texture = table.Get(run.BeginFrame(), run.Graph);
            run.Present();

            return texture is not null;
        });

        return texture;
    }
}
