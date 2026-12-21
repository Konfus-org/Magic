using System.ComponentModel;
using Magic.Debugging;
using Magic.Projects;

namespace Magic.Graphics.Gpu;

/// <summary>
/// How the materials sample the textures of the world, which the renderer reads when it loads a texture.
/// </summary>
[Category("Rendering.Textures")]
public sealed class TextureSettings : ISettings
{
    /// <summary>
    /// How each texture is sampled: as its asset says, in hard texels, or smooth.
    /// </summary>
    [RequireRestart]
    public TextureFilterChoice Filter { get; set; }

    /// <summary>
    /// The most samples along a surface seen at a slant, for a texture sampled smooth, 1 to 16. At 1, a texture is
    /// soft at a slant. A value out of the range becomes the nearest value in it, with a warning.
    /// </summary>
    [RequireRestart]
    public int Anisotropy
    {
        get;
        set
        {
            field = Math.Clamp(value, 1, 16);
            if (field != value)
                Log.Warn($"Rendering.Textures.Anisotropy is 1 to 16, so {value} becomes {field}.");
        }
    } = 16;
}
