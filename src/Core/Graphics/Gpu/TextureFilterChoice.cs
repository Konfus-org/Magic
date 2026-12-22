namespace Magic.Graphics.Gpu;

/// <summary>
/// The filter that the materials sample each texture with.
/// </summary>
public enum TextureFilterChoice
{
    /// <summary>
    /// As the asset of the texture says.
    /// </summary>
    Asset,

    /// <summary>
    /// The nearest texel of the nearest mip level: hard texels.
    /// </summary>
    Nearest,

    /// <summary>
    /// A blend of the nearest texels and mip levels: smooth.
    /// </summary>
    Linear,
}
