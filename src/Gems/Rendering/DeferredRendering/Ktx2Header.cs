using System.Buffers.Binary;
using Magic.Utils;

namespace Magic.DeferredRendering;

/// <summary>
/// The header of a <c>.ktx2</c> file without supercompression, and where the texels of its first level are (KTX File
/// Format Specification 2.0, section 3).
/// </summary>
/// <param name="Format">The <c>VkFormat</c> of the texels.</param>
/// <param name="Width">Texels along x.</param>
/// <param name="Height">Texels along y; 0 for a 1D texture.</param>
/// <param name="Depth">Texels along z; 0 for a texture that is not 3D.</param>
/// <param name="LayerCount">The layers of an array texture; 0 for a texture that is not an array.</param>
/// <param name="FaceCount">6 for a cube map, otherwise 1.</param>
/// <param name="LevelOffset">Where the first level starts in the file, in bytes.</param>
/// <param name="LevelLength">The bytes of the first level: each layer, then each face, then z, y and x.</param>
internal readonly record struct Ktx2Header(
    uint Format,
    int Width,
    int Height,
    int Depth,
    int LayerCount,
    int FaceCount,
    int LevelOffset,
    int LevelLength
)
{
    /// <summary>
    /// <c>VK_FORMAT_R16G16B16A16_SFLOAT</c>: four 16-bit floats for each texel.
    /// </summary>
    public const uint Rgba16Float = 97;

    private const int LevelIndexOffset = 80;

    /// <summary>
    /// The offset, the length and the length without supercompression of a level, each 8 bytes.
    /// </summary>
    private const int LevelIndexBytes = 24;

    /// <summary>
    /// The first bytes of every KTX2 file.
    /// </summary>
    private static ReadOnlySpan<byte> Identifier =>
        [0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// Reads the header of <paramref name="file"/>, which is at <paramref name="path"/>.
    /// </summary>
    /// <returns>
    /// A failure when the file is not KTX2, has supercompression, or does not hold the whole of its first level. The
    /// caller checks the format and the size.
    /// </returns>
    public static Result<Ktx2Header> Read(ReadOnlySpan<byte> file, string path)
    {
        if (file.Length < LevelIndexOffset + LevelIndexBytes || !file[..Identifier.Length].SequenceEqual(Identifier))
            return Result.Failure($"{path} is not a KTX2 file.");

        // .NET has no decoder for Zstandard, which is the supercompression that KTX2 files have most.
        uint supercompression = BinaryPrimitives.ReadUInt32LittleEndian(file[44..]);
        if (supercompression != 0)
            return Result.Failure($"{path} has supercompression {supercompression}, which is not read.");

        long offset = BinaryPrimitives.ReadInt64LittleEndian(file[LevelIndexOffset..]);
        long length = BinaryPrimitives.ReadInt64LittleEndian(file[(LevelIndexOffset + 8)..]);
        if (offset < 0 || length < 0 || offset > file.Length || length > file.Length - offset)
            return Result.Failure($"{path} does not hold the whole of its first level.");

        return Result.Success(
            new Ktx2Header(
                BinaryPrimitives.ReadUInt32LittleEndian(file[12..]),
                BinaryPrimitives.ReadInt32LittleEndian(file[20..]),
                BinaryPrimitives.ReadInt32LittleEndian(file[24..]),
                BinaryPrimitives.ReadInt32LittleEndian(file[28..]),
                BinaryPrimitives.ReadInt32LittleEndian(file[32..]),
                BinaryPrimitives.ReadInt32LittleEndian(file[36..]),
                (int)offset,
                (int)length
            )
        );
    }
}
