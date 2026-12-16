using System.Runtime.InteropServices;

namespace Magic.SSCMReflections;

/// <summary>
/// The twin of <c>NeedConstants</c> in <c>SSCMReflections/Cube.slang</c>: what the count of the pixels that read the
/// cube reads and writes.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct NeedConstants
{
    /// <summary>
    /// The depth of the view's prepass.
    /// </summary>
    public uint Depth;

    /// <summary>
    /// The base colour of the view's prepass, with the perceptual roughness in the alpha.
    /// </summary>
    public uint Albedo;

    /// <summary>
    /// The constants of the view's transparency layers, 0 for none.
    /// </summary>
    public uint Layers;

    /// <summary>
    /// The buffer of the count, one word.
    /// </summary>
    public uint Pixels;

    /// <summary>
    /// The perceptual roughness from which a surface does not read the cube.
    /// </summary>
    public float MaxPerceptualRoughness;
}
