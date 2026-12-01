using Magic.Assets;

namespace Magic.PostEffects;

/// <summary>
/// A 3D look-up table of a tonemap, as Bevy's <c>TonemappingLuts</c> hold them: <see cref="Size"/> texels along each
/// edge, each four 16-bit floats (RGBA), x first, then y, then z.
/// </summary>
/// <remarks>
/// The tonemap reads it at the log-encoded colour and gets the colour for the display, linear.
/// </remarks>
public sealed class TonemappingLut : IAsset<TonemappingLut>
{
    public required int Size { get; init; }

    public required ReadOnlyMemory<byte> Texels { get; init; }
}
