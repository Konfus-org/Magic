using System.Buffers;
using System.Linq;
using Magic.Media;
using Magic.Utils;
using Xunit;

namespace Magic.SdlTextureImporter.Tests;

/// <summary>
/// An image file as a texture that is ready to upload, and the same texture in the cache.
/// </summary>
public sealed class ImporterTests
{
    // Red, green, then blue and a clear white.
    private static readonly byte[] _fourTexels = [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 0];

    [Fact]
    public async Task AnImageGivesItsTexelsFromTheTopLeft()
    {
        Result<Texture> texture = await Images
            .ImportAsync(Images.CreateTga(2, 2, _fourTexels), Images.Plain)
            .ConfigureAwait(true);

        Assert.Equal(_fourTexels, texture.Value?.Pixels.ToArray());
    }

    [Fact]
    public async Task ATextureHasTheSizeOfItsImage()
    {
        Result<Texture> texture = await Images
            .ImportAsync(Images.CreateTga(3, 5, Images.Fill(3, 5, 9, 9, 9, 255)), Images.Plain)
            .ConfigureAwait(true);

        Assert.Equal((3, 5), (texture.Value?.Width, texture.Value?.Height));
    }

    [Theory]
    [InlineData(TextureUsage.Color, true, TextureFormat.Bc7Srgb)]
    [InlineData(TextureUsage.Color, false, TextureFormat.Rgba8Srgb)]
    [InlineData(TextureUsage.Normal, true, TextureFormat.Bc7Unorm)]
    [InlineData(TextureUsage.Normal, false, TextureFormat.Rgba8Unorm)]
    [InlineData(TextureUsage.Mask, true, TextureFormat.Bc7Unorm)]
    [InlineData(TextureUsage.Mask, false, TextureFormat.Rgba8Unorm)]
    public async Task OnlyAColorIsSrgb(TextureUsage usage, bool isCompressed, TextureFormat expected)
    {
        TextureImport import = Images.Plain with { Usage = usage, IsCompressed = isCompressed };

        Result<Texture> texture = await Images
            .ImportAsync(Images.CreateTga(2, 2, _fourTexels), import)
            .ConfigureAwait(true);

        Assert.Equal(expected, texture.Value?.Format);
    }

    [Fact]
    public async Task EachLevelIsHalfTheOneAboveDownToOneTexel()
    {
        Result<Texture> texture = await Images
            .ImportAsync(
                Images.CreateTga(8, 3, Images.Fill(8, 3, 9, 9, 9, 255)),
                Images.Plain with
                {
                    HasMipmaps = true,
                }
            )
            .ConfigureAwait(true);

        Assert.Equal(
            [
                new TextureLevel(8, 3, 0, 96),
                new TextureLevel(4, 1, 96, 16),
                new TextureLevel(2, 1, 112, 8),
                new TextureLevel(1, 1, 120, 4),
            ],
            texture.Value?.Levels ?? []
        );
    }

    [Fact]
    public async Task ACompressedLevelHasABlockForEachStartedFourTexels()
    {
        Result<Texture> texture = await Images
            .ImportAsync(
                Images.CreateTga(5, 4, Images.Fill(5, 4, 9, 9, 9, 255)),
                Images.Plain with
                {
                    HasMipmaps = true,
                    IsCompressed = true,
                }
            )
            .ConfigureAwait(true);

        Assert.Equal(
            [new TextureLevel(5, 4, 0, 32), new TextureLevel(2, 2, 32, 16), new TextureLevel(1, 1, 48, 16)],
            texture.Value?.Levels ?? []
        );
    }

    [Fact]
    public async Task ABlockPastTheEdgeOfAnImageOfOneColorIsAsTheOthers()
    {
        Result<Texture> texture = await Images
            .ImportAsync(
                Images.CreateTga(5, 5, Images.Fill(5, 5, 200, 100, 50, 255)),
                Images.Plain with
                {
                    IsCompressed = true,
                }
            )
            .ConfigureAwait(true);

        byte[] blocks = texture.Value?.Pixels.ToArray() ?? [];
        Assert.Equal([.. Enumerable.Repeat(blocks[..16], 4).SelectMany(static block => block)], blocks);
    }

    [Fact]
    public async Task ASmallerLevelKeepsThePartOfTheCutOutThatShows()
    {
        // One column of four is solid. Half the size, each texel is at most half solid, which the cutoff would hide.
        byte[] texels =
        [
            .. Enumerable
                .Range(0, 16 * 16)
                .SelectMany(static index => new byte[] { 9, 9, 9, index % 4 == 1 ? (byte)255 : (byte)0 }),
        ];

        Result<Texture> texture = await Images
            .ImportAsync(Images.CreateTga(16, 16, texels), Images.Plain with { HasMipmaps = true, AlphaCutoff = 0.75f })
            .ConfigureAwait(true);

        Assert.Equal(0.5, GetPartOver(texture.Value, level: 1, cutoff: 0.75f));
    }

    [Fact]
    public async Task AnSvgIsAsWideAsItsSettingsSay()
    {
        Result<Texture> texture = await Images
            .ImportSvgAsync(
                """<svg xmlns="http://www.w3.org/2000/svg" width="10" height="20"><rect width="10" height="20"/></svg>""",
                Images.Plain with
                {
                    Size = 40,
                }
            )
            .ConfigureAwait(true);

        Assert.Equal((40, 80), (texture.Value?.Width, texture.Value?.Height));
    }

    [Fact]
    public async Task AFileThatIsNoImageFails()
    {
        Result<Texture> texture = await Images.ImportAsync([1, 2, 3], Images.Plain, "Wall.png").ConfigureAwait(true);

        Assert.StartsWith("it did not decode: ", texture.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATextureComesOutOfTheCacheAsItWentIn()
    {
        TextureImport import = new()
        {
            Usage = TextureUsage.Mask,
            IsCompressed = false,
            Size = 7,
            Filter = TextureFilter.Nearest,
            Wrap = TextureWrap.Mirror,
            AlphaCutoff = 0.25f,
        };
        Result<Texture> texture = await Images
            .ImportAsync(Images.CreateTga(2, 2, _fourTexels), import)
            .ConfigureAwait(true);
        Importer importer = new();
        ArrayBufferWriter<byte> bytes = new();
        importer.Write(texture.Value ?? throw new InvalidOperationException(texture.Error), bytes);

        Result<Texture> read = importer.Read(bytes.WrittenSpan);

        Assert.Equivalent(Describe(texture.Value), Describe(read.Value), strict: true);
    }

    [Fact]
    public async Task AnEntryOfTheCacheThatIsCutShortThrows()
    {
        Result<Texture> texture = await Images
            .ImportAsync(Images.CreateTga(2, 2, _fourTexels), Images.Plain)
            .ConfigureAwait(true);
        Importer importer = new();
        ArrayBufferWriter<byte> bytes = new();
        importer.Write(texture.Value ?? throw new InvalidOperationException(texture.Error), bytes);

        Assert.Throws<ArgumentOutOfRangeException>(() => importer.Read(bytes.WrittenSpan[..^1]));
    }

    // The part of the texels of a level whose alpha is over the cutoff.
    private static double GetPartOver(Texture? texture, int level, float cutoff)
    {
        TextureLevel held = texture?.Levels[level] ?? default;
        byte[] texels = texture?.Pixels.Slice(held.Offset, held.Size).ToArray() ?? [];

        return texels.Chunk(4).Average(texel => texel[3] > cutoff * 255 ? 1.0 : 0.0);
    }

    private static object Describe(Texture? texture) =>
        new
        {
            texture?.Width,
            texture?.Height,
            texture?.Format,
            texture?.Levels,
            texture?.Import,
            Pixels = texture?.Pixels.ToArray(),
        };
}
