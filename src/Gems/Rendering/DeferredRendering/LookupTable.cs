using Magic.Media;

namespace Magic.DeferredRendering;

/// <summary>
/// A table that a shader looks up, as Bevy's KTX2 tables hold it: <see cref="Depth"/> slices of <see cref="Size"/> by
/// <see cref="Size"/> texels, each four 16-bit floats (RGBA), x first, then y, then the slice.
/// </summary>
/// <remarks>
/// A slice is a layer of an array, as the two layers of the rect lights' table, or a step along z of a cube, as in a
/// tonemap's table.
/// </remarks>
internal sealed class LookupTable : IAsset<LookupTable>
{
    public required int Size { get; init; }

    public required int Depth { get; init; }

    public required ReadOnlyMemory<byte> Texels { get; init; }
}
