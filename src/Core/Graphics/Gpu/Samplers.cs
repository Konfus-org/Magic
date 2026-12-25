using Magic.Graphics.Api;
using Magic.Media;

namespace Magic.Graphics.Gpu;

/// <summary>
/// The samplers that the passes of the rendering gems share.
/// </summary>
/// <remarks>
/// Each reads past a texture's edge as the edge.
/// </remarks>
public static class Samplers
{
    /// <summary>
    /// The nearest texel of the nearest mip level: for data that must not blend, as depth and G-buffer fields.
    /// </summary>
    public static readonly SamplerDescription NearestClamp = new()
    {
        Filter = TextureFilter.Nearest,
        MipFilter = TextureFilter.Nearest,
        Wrap = TextureWrap.Clamp,
    };

    /// <summary>
    /// A blend of the four nearest texels of the nearest mip level.
    /// </summary>
    public static readonly SamplerDescription LinearClamp = new()
    {
        Filter = TextureFilter.Linear,
        MipFilter = TextureFilter.Nearest,
        Wrap = TextureWrap.Clamp,
    };

    /// <summary>
    /// A blend of the four nearest texels of each of the two nearest mip levels.
    /// </summary>
    public static readonly SamplerDescription TrilinearClamp = new()
    {
        Filter = TextureFilter.Linear,
        MipFilter = TextureFilter.Linear,
        Wrap = TextureWrap.Clamp,
    };
}
