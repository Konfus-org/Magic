using System.Buffers.Binary;
using System.Collections.Immutable;
using Magic.Assets.Pipeline;
using Magic.Utils;

namespace Magic.PostEffects;

/// <summary>
/// Reads a <c>.ktx2</c> file into a <see cref="TonemappingLut"/>: a cube of RGBA 16-bit floats, one level, without
/// supercompression.
/// </summary>
/// <remarks>
/// Bevy ships its LUTs as KTX2 with Zstandard supercompression. The gem's copy has the same header, data format
/// descriptor and texels, with the supercompression taken off, as .NET has no Zstandard decoder.
/// </remarks>
public sealed class Importer : IAssetImporter<TonemappingLut>
{
    /// <summary>
    /// <c>VK_FORMAT_R16G16B16A16_SFLOAT</c>.
    /// </summary>
    private const uint Rgba16Float = 97;

    private const int TexelBytes = 8;

    private const int LevelIndexOffset = 80;

    internal Importer() { }

    public int Version => 1;

    public ImmutableArray<string> Extensions { get; } = [".ktx2"];

    /// <summary>
    /// The first bytes of every KTX2 file.
    /// </summary>
    private static ReadOnlySpan<byte> Identifier =>
        [0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A];

    public Task<Result<TonemappingLut>> ImportAsync(
        AssetFile file,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    ) => Task.FromResult(Import(file.Bytes.Span, file.Path));

    /// <summary>
    /// The LUT in <paramref name="file"/>, after the KTX2 header (KTX File Format Specification 2.0, section 3).
    /// </summary>
    private static Result<TonemappingLut> Import(ReadOnlySpan<byte> file, string path)
    {
        if (file.Length < LevelIndexOffset + 24 || !file[..Identifier.Length].SequenceEqual(Identifier))
            return Result.Failure($"{path} is not a KTX2 file.");

        uint format = BinaryPrimitives.ReadUInt32LittleEndian(file[12..]);
        int width = BinaryPrimitives.ReadInt32LittleEndian(file[20..]);
        int height = BinaryPrimitives.ReadInt32LittleEndian(file[24..]);
        int depth = BinaryPrimitives.ReadInt32LittleEndian(file[28..]);
        uint supercompression = BinaryPrimitives.ReadUInt32LittleEndian(file[44..]);
        if (format != Rgba16Float || width != height || depth != width || width <= 0 || supercompression != 0)
        {
            return Result.Failure(
                $"{path} is not a cube of RGBA 16-bit floats without supercompression: format {format}, {width} by "
                    + $"{height} by {depth}, supercompression {supercompression}."
            );
        }

        // The first level's offset and length: the only level a LUT has.
        long offset = BinaryPrimitives.ReadInt64LittleEndian(file[LevelIndexOffset..]);
        long length = BinaryPrimitives.ReadInt64LittleEndian(file[(LevelIndexOffset + 8)..]);
        if (length != (long)width * height * depth * TexelBytes || offset < 0 || offset + length > file.Length)
            return Result.Failure($"{path} has no level of {width} by {height} by {depth} texels.");

        return Result.Success(
            new TonemappingLut { Size = width, Texels = file.Slice((int)offset, (int)length).ToArray() }
        );
    }
}
