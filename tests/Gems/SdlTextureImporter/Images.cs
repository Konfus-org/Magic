using System.Linq;
using System.Text;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.SdlTextureImporter.Tests;

/// <summary>
/// Image files in memory, and their import.
/// </summary>
internal static class Images
{
    /// <summary>
    /// The settings of a texture whose texels a test can read: one level that is not compressed.
    /// </summary>
    public static TextureImport Plain { get; } = new() { HasMipmaps = false, IsCompressed = false };

    /// <summary>
    /// A TGA file of <paramref name="texels"/>, which are R, G, B, A bytes from the top row down.
    /// </summary>
    public static byte[] CreateTga(int width, int height, byte[] texels)
    {
        // True color with no map, 32 bits for each texel, 8 of them alpha, from the top left. TGA holds B, G, R, A.
        byte[] header = [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)width, 0, (byte)height, 0, 32, 0x28];

        return
        [
            .. header,
            .. texels.Chunk(4).SelectMany(static texel => new[] { texel[2], texel[1], texel[0], texel[3] }),
        ];
    }

    /// <summary>
    /// The texels of an image of one color.
    /// </summary>
    public static byte[] Fill(int width, int height, params byte[] texel) =>
        [.. Enumerable.Repeat(texel, width * height).SelectMany(static held => held)];

    public static Task<Result<Texture>> ImportAsync(byte[] file, TextureImport import, string path = "Wall.tga") =>
        new Importer().ImportAsync(new AssetFile(1, path, file, import), null, CancellationToken.None);

    public static Task<Result<Texture>> ImportSvgAsync(string svg, TextureImport import) =>
        ImportAsync(Encoding.UTF8.GetBytes(svg), import, "Icon.svg");
}
