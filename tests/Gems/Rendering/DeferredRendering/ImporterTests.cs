using System.Buffers.Binary;
using System.Linq;
using Magic.Media.Pipeline;
using Magic.Utils;
using Xunit;

namespace Magic.DeferredRendering.Tests;

/// <summary>
/// The tables that the importer reads from the KTX2 files: an array or a volume of square slices of RGBA 16-bit floats.
/// </summary>
public sealed class ImporterTests
{
    // The offsets of the fields of the header, from the KTX2 specification.
    private const int Format = 12;

    private const int Width = 20;

    private const int Height = 24;

    private const int Depth = 28;

    private const int Layers = 32;

    private const int Faces = 36;

    private const int Supercompression = 44;

    private const int LevelOffset = 80;

    private const int LevelLength = 88;

    private const int Start = 104;

    // VK_FORMAT_R16G16B16A16_SFLOAT.
    private const int Rgba16Float = 97;

    [Fact]
    public async Task AnArrayGivesATableWithASliceForEachLayer()
    {
        byte[] file = CreateFile(size: 2, layers: 3, depth: 0);

        Result<LookupTable> table = await ImportAsync(file);

        Assert.Equal((2, 3), (table.Value?.Size, table.Value?.Depth));
    }

    [Fact]
    public async Task AVolumeGivesATableWithItsDepth()
    {
        byte[] file = CreateFile(size: 2, layers: 0, depth: 5);

        Result<LookupTable> table = await ImportAsync(file);

        Assert.Equal((2, 5), (table.Value?.Size, table.Value?.Depth));
    }

    [Fact]
    public async Task ATableHoldsTheBytesOfTheFirstLevel()
    {
        byte[] file = CreateFile(size: 2, layers: 1, depth: 0);

        Result<LookupTable> table = await ImportAsync(file);

        Assert.Equal(file[Start..], table.Value?.Texels.ToArray());
    }

    [Fact]
    public async Task AFileOfAnotherKindIsRefused()
    {
        byte[] file = CreateFile(size: 2, layers: 1, depth: 0);
        file[1] = (byte)'?';

        Result<LookupTable> table = await ImportAsync(file);

        Assert.Contains("not a KTX2 file", table.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileThatEndsInItsHeaderIsRefused()
    {
        byte[] file = CreateFile(size: 2, layers: 1, depth: 0)[..90];

        Result<LookupTable> table = await ImportAsync(file);

        Assert.Contains("not a KTX2 file", table.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileThatEndsInItsLevelIsRefused()
    {
        byte[] file = CreateFile(size: 2, layers: 1, depth: 0)[..^1];

        Result<LookupTable> table = await ImportAsync(file);

        Assert.Contains("whole of its first level", table.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Supercompression, 2, "supercompression 2")]
    [InlineData(Format, 37, "format 37")]
    [InlineData(Height, 4, "2 by 4")]
    [InlineData(Width, 0, "0 by 2")]
    [InlineData(Faces, 6, "6 faces")]
    [InlineData(Layers, 0, "0 layers")]
    [InlineData(Depth, 1, "by 1, 1 layers")]
    [InlineData(LevelLength, 24, "1 slices of 2 by 2")]
    public async Task AFieldThatATableCannotHaveIsNamed(int field, int value, string named)
    {
        byte[] file = CreateFile(size: 2, layers: 1, depth: 0);
        Write(file, field, value);

        Result<LookupTable> table = await ImportAsync(file);

        Assert.Contains(named, table.Error, StringComparison.Ordinal);
    }

    private static Task<Result<LookupTable>> ImportAsync(byte[] file) =>
        new Importer().ImportAsync(
            new AssetFile(1, "Table.ktx2", file, null),
            null,
            TestContext.Current.CancellationToken
        );

    // A file whose one level holds the bytes 0, 1, 2 and so on.
    private static byte[] CreateFile(int size, int layers, int depth)
    {
        int length = size * size * Math.Max(layers, depth) * 8;
        byte[] file = new byte[Start + length];
        ReadOnlySpan<byte> identifier = [0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A];
        identifier.CopyTo(file);
        Write(file, Format, Rgba16Float);
        Write(file, Width, size);
        Write(file, Height, size);
        Write(file, Depth, depth);
        Write(file, Layers, layers);
        Write(file, Faces, 1);
        Write(file, LevelOffset, Start);
        Write(file, LevelLength, length);
        Enumerable.Range(0, length).Select(static i => (byte)i).ToArray().CopyTo(file, Start);

        return file;
    }

    private static void Write(byte[] file, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(offset), value);
}
