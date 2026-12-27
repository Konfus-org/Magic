using Magic.Media;
using Magic.Utils;
using Xunit;

namespace Magic.SdlTextureImporter.Tests;

/// <summary>
/// A texture as a PNG file.
/// </summary>
public sealed class ExporterTests
{
    [Fact]
    public async Task ThePngHasTheTexelsOfTheTexture()
    {
        byte[] texels = [255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 64, 1, 2, 3, 255];
        Texture texture = CreateTexture(texels, Images.Plain);

        Result<ReadOnlyMemory<byte>> png = await new Exporter()
            .ExportAsync(texture, includesDefaults: false, null, CancellationToken.None)
            .ConfigureAwait(true);

        Result<Texture> read = await Images
            .ImportAsync(png.Value.ToArray(), Images.Plain, "Wall.png")
            .ConfigureAwait(true);
        Assert.Equal(texels, read.Value?.Pixels.ToArray());
    }

    [Fact]
    public async Task ACompressedTextureIsNotWritten()
    {
        Texture texture = CreateTexture(new byte[16], Images.Plain with { IsCompressed = true });

        Result<ReadOnlyMemory<byte>> png = await new Exporter()
            .ExportAsync(texture, includesDefaults: false, null, CancellationToken.None)
            .ConfigureAwait(true);

        Assert.Contains("block-compressed", png.Error, StringComparison.Ordinal);
    }

    private static Texture CreateTexture(byte[] texels, TextureImport import) =>
        new()
        {
            Width = 2,
            Height = 2,
            Format = TextureFormat.Rgba8Srgb,
            Pixels = texels,
            Levels = [new TextureLevel(2, 2, 0, texels.Length)],
            Import = import,
        };
}
