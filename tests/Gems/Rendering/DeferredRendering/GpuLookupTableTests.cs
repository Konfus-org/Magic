using System.Text;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.DeferredRendering.Tests;

/// <summary>
/// A lookup table on the GPU, which loads when it is made and goes on the GPU at the first ask after that.
/// </summary>
public sealed class GpuLookupTableTests
{
    private const ulong SizesId = 7;

    // The 32 bytes of 2 x 2 texels, and those of an edit.
    private const string Texels = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdef";

    private const string EditedTexels = "fedcbaZYXWVUTSRQPONMLKJIHGFEDCBA";

    [Fact]
    public void ATableThatLoadedHasItsTexelsOnTheGpu()
    {
        using RenderTestRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/Sizes.lut");

        GpuTexture? texture = Settle(run, table);

        Assert.Equal(Encoding.UTF8.GetBytes(Texels), run.Api.GetPixels(texture ?? default));
    }

    [Fact]
    public void ATableHasTheSizeAndTheDepthOfItsAsset()
    {
        using RenderTestRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/Sizes.lut");

        GpuTexture? texture = Settle(run, table);

        TextureDescription description = run.Api.GetDescription(texture ?? default);
        Assert.Equal((2, 2, 1), (description.Width, description.Height, description.Depth));
    }

    [Fact]
    public void ATableOnTheGpuIsNotUploadedAgain()
    {
        using RenderTestRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/Sizes.lut");
        Settle(run, table);
        table.Get(run.BeginFrame(), run.Graph);

        IReadOnlyList<GpuPass> passes = run.Present();

        Assert.Empty(passes);
    }

    [Fact]
    public void ATableThatDidNotLoadFailsTheFrameWithItsFailure()
    {
        using RenderTestRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/None.lut");

        RenderFrame frame = SettleFailure(run, table);

        Assert.Equal([(RenderFailureKind.Resource, "There is no light")], frame.Failures);
    }

    [Fact]
    public void ATableWithNoRoomInTheUploadRingIsNotThere()
    {
        using RenderTestRun run = CreateRun();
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

    [Fact]
    public void ATableWhoseFileChangedHasItsNewTexels()
    {
        using RenderTestRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/Sizes.lut");
        Settle(run, table);
        run.WriteAsset<LookupTable>("Sizes.lut", SizesId, EditedTexels);
        byte[] texels = [];

        run.UpdateUntil(() =>
        {
            GpuTexture? texture = table.Get(run.BeginFrame(), run.Graph);
            run.Present();
            texels = run.Api.GetPixels(texture ?? default);

            return texels[0] != Texels[0];
        });

        Assert.Equal(Encoding.UTF8.GetBytes(EditedTexels), texels);
    }

    [Fact]
    public void ATableWhoseFileIsGoneStaysInUse()
    {
        using RenderTestRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/Sizes.lut");
        GpuTexture? before = Settle(run, table);
        run.DeleteAsset("Sizes.lut");

        // The load of a file that is gone fails at once, so this ask takes in the failure.
        GpuTexture? after = table.Get(run.BeginFrame(), run.Graph);

        Assert.Equal(before, after);
    }

    [Fact]
    public void ATableWhoseFileComesAfterItFailedIsThere()
    {
        using RenderTestRun run = CreateRun();
        GpuLookupTable table = Create(run, "Tests/Late.lut");
        SettleFailure(run, table);
        run.WriteAsset<LookupTable>("Late.lut", 8, Texels);

        GpuTexture? texture = Settle(run, table);

        Assert.Equal(Encoding.UTF8.GetBytes(Texels), run.Api.GetPixels(texture ?? default));
    }

    // A run whose project holds a table of one slice of 2 x 2 texels, which are the text of its file.
    private static RenderTestRun CreateRun() =>
        new(
            [new TestAsset("Sizes.lut", SizesId, nameof(LookupTable), Texels)],
            static gem =>
                gem.Asset<LookupTable>()
                    .Provides(static _ => new TextImporter<LookupTable>(
                        ".lut",
                        static text =>
                            Result.Success(
                                new LookupTable
                                {
                                    Size = 2,
                                    Depth = 1,
                                    Texels = Encoding.UTF8.GetBytes(text),
                                }
                            )
                    ))
        );

    private static GpuLookupTable Create(RenderTestRun run, string path) =>
        new(run.Assets, path, new ResourceHandle<GpuTexture>("Table"), "There is no light");

    // Asks for the table in each frame until it is there. A worker loads the file, so the load has no frame in which
    // it must arrive.
    private static GpuTexture? Settle(RenderTestRun run, GpuLookupTable table)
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

    // Asks for the table in each frame until its load failed, and gives the frame that has the failure.
    private static RenderFrame SettleFailure(RenderTestRun run, GpuLookupTable table)
    {
        RenderFrame frame = default;
        run.UpdateUntil(() =>
        {
            frame = run.BeginFrame();
            table.Get(frame, run.Graph);

            return !frame.Failures.IsEmpty;
        });

        return frame;
    }
}
