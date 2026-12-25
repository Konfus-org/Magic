using System.Collections.Immutable;

namespace Magic.Media;

/// <summary>
/// How the texels of a <see cref="Texture"/> are stored.
/// </summary>
/// <remarks>
/// A BC7 format stores a 4 x 4 block of texels in each 16 bytes. A level smaller than a block takes one block.
/// </remarks>
public enum TextureFormat : byte
{
    /// <summary>
    /// Data such as normals, read as it is.
    /// </summary>
    Rgba8Unorm,

    /// <summary>
    /// Colour, read as linear from sRGB.
    /// </summary>
    Rgba8Srgb,

    Bc7Unorm,
    Bc7Srgb,
}

/// <summary>
/// What a <see cref="Texture"/>'s pixels are, which picks its colour space.
/// </summary>
public enum TextureUsage : byte
{
    /// <summary>
    /// Colour, in sRGB.
    /// </summary>
    Color,

    /// <summary>
    /// A normal map: linear.
    /// </summary>
    Normal,

    /// <summary>
    /// Data, such as roughness, metalness or occlusion: linear.
    /// </summary>
    Mask,
}

/// <summary>
/// How a <see cref="Texture"/> is read between texels.
/// </summary>
public enum TextureFilter : byte
{
    Linear,
    Nearest,
}

/// <summary>
/// What is read past a <see cref="Texture"/>'s edge.
/// </summary>
public enum TextureWrap : byte
{
    /// <summary>
    /// The edge texel.
    /// </summary>
    Clamp,

    /// <summary>
    /// The texture again.
    /// </summary>
    Repeat,

    /// <summary>
    /// The texture again, mirrored every other time.
    /// </summary>
    Mirror,
}

/// <summary>
/// One mip level of a <see cref="Texture"/>: its size in texels, and where its bytes are in
/// <see cref="Texture.Pixels"/>.
/// </summary>
public readonly record struct TextureLevel(int Width, int Height, int Offset, int Size);

/// <summary>
/// An image, decoded and ready to upload: every mip level in <see cref="Pixels"/>, level 0 first, tightly packed.
/// </summary>
/// <remarks>
/// Its importer already converted it to <see cref="Format"/> and made its mips, so the renderer only copies bytes.
/// </remarks>
public sealed class Texture : IAsset<Texture>
{
    /// <inheritdoc/>
    public static Type ImportSettings => typeof(TextureImport);

    public required int Width { get; init; }

    public required int Height { get; init; }

    public required TextureFormat Format { get; init; }

    public required ReadOnlyMemory<byte> Pixels { get; init; }

    /// <summary>
    /// Where each mip level is in <see cref="Pixels"/>; one when it has no mips.
    /// </summary>
    public required ImmutableArray<TextureLevel> Levels { get; init; }

    /// <summary>
    /// The import settings that it was made with, which its <c>.meta</c> sets.
    /// </summary>
    public TextureImport Import { get; init; } = new();
}

/// <summary>
/// The import settings of a <see cref="Texture"/>, which its <c>.meta</c> sets, each with its default.
/// </summary>
public sealed record TextureImport
{
    /// <summary>
    /// What its pixels are, which picks <see cref="Texture.Format"/>'s colour space.
    /// </summary>
    public TextureUsage Usage { get; init; } = TextureUsage.Color;

    /// <summary>
    /// Whether it has the mip chain, each level half the one above, down to one texel.
    /// </summary>
    /// <remarks>
    /// Turn it off for an image that only ever shows at its size.
    /// </remarks>
    public bool HasMipmaps { get; init; } = true;

    /// <summary>
    /// Whether its levels are packed into blocks.
    /// </summary>
    /// <remarks>
    /// Turn it off for an image that the CPU reads, such as a window's icon.
    /// </remarks>
    public bool IsCompressed { get; init; } = true;

    /// <summary>
    /// For an <c>.svg</c>: the width, in pixels, it is drawn at, its height kept in proportion; 0 is the size the file
    /// states.
    /// </summary>
    public int Size { get; init; }

    /// <summary>
    /// How it is read between texels.
    /// </summary>
    public TextureFilter Filter { get; init; } = TextureFilter.Linear;

    /// <summary>
    /// What is read past its edge.
    /// </summary>
    public TextureWrap Wrap { get; init; } = TextureWrap.Repeat;

    /// <summary>
    /// For the colour map of a masked material: the material's alpha cutoff.
    /// </summary>
    /// <remarks>
    /// Each mip level then keeps the part of the texture at or over the cutoff that the full size has, so that the
    /// cut-out does not thin out or fill in far away. 0 is no cutoff.
    /// </remarks>
    public float AlphaCutoff { get; init; }
}
