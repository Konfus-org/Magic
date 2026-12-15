using System.Collections.Immutable;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.DeferredRendering;

/// <summary>
/// Reads a <c>.ktx2</c> file into a <see cref="LookupTable"/>: an array of square layers or a volume of square
/// slices, of RGBA 16-bit floats, one level, without supercompression.
/// </summary>
/// <remarks>
/// Bevy ships its tables as KTX2 with Zstandard supercompression. A gem's copy has the same header, data format
/// descriptor and texels, with the supercompression taken off, as .NET has no Zstandard decoder.
/// </remarks>
public sealed class Importer : IAssetImporter<LookupTable>
{
    private const int TexelBytes = 8;

    internal Importer() { }

    public int Version => 2;

    public ImmutableArray<string> Extensions { get; } = [".ktx2"];

    public Task<Result<LookupTable>> ImportAsync(
        AssetFile file,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    ) => Task.FromResult(Import(file.Bytes.Span, file.Path));

    /// <summary>
    /// The table in <paramref name="file"/>, after the KTX2 header.
    /// </summary>
    private static Result<LookupTable> Import(ReadOnlySpan<byte> file, string path)
    {
        Result<Ktx2Header> read = Ktx2Header.Read(file, path);
        if (!read.Ok)
            return Result.Failure(read.Error);

        Ktx2Header header = read.Value;
        int size = header.Width;

        // An array has layers and no depth. A volume has a depth and no layers.
        bool isArray = header.Depth == 0 && header.LayerCount > 0;
        bool isVolume = header.Depth > 0 && header.LayerCount == 0;
        int depth = isArray ? header.LayerCount : header.Depth;
        bool isTable = header.Format == Ktx2Header.Rgba16Float && header.Height == size && size > 0;
        if (!isTable || header.FaceCount != 1 || !(isArray || isVolume))
        {
            return Result.Failure(
                $"{path} is not an array or a volume of square slices of RGBA 16-bit floats: format {header.Format}, "
                    + $"{header.Width} by {header.Height} by {header.Depth}, {header.LayerCount} layers, "
                    + $"{header.FaceCount} faces."
            );
        }

        // The first level: the only level a table has.
        if (header.LevelLength != (long)size * size * depth * TexelBytes)
            return Result.Failure($"{path} has no level of {depth} slices of {size} by {size} texels.");

        return Result.Success(
            new LookupTable
            {
                Size = size,
                Depth = depth,
                Texels = file.Slice(header.LevelOffset, header.LevelLength).ToArray(),
            }
        );
    }
}
