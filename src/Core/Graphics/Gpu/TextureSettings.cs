using Magic.Debugging;
using Magic.Projects;

namespace Magic.Graphics.Gpu;

/// <summary>
/// How the materials sample the textures of the world, which the renderer reads when it loads a texture.
/// </summary>
public sealed class TextureSettings
{
    private readonly Log _log;

    internal TextureSettings(Log log) => _log = log;

    /// <summary>
    /// How each texture is sampled: as its asset says, in hard texels, or smooth.
    /// </summary>
    [Restart]
    public TextureFilterChoice Filter { get; set; }

    /// <summary>
    /// The most samples along a surface seen at a slant, for a texture sampled smooth, 1 to 16.
    /// </summary>
    /// <remarks>
    /// At 1, a texture is soft at a slant. A value out of the range becomes the nearest value in it, with a warning.
    /// </remarks>
    [Restart]
    public int Anisotropy
    {
        get;
        set
        {
            field = Math.Clamp(value, 1, 16);
            if (field != value)
                _log.Warn($"Rendering.Textures.Anisotropy is 1 to 16, so {value} becomes {field}.");
        }
    } = 16;
}
