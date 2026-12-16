using System.Runtime.InteropServices;

namespace Magic.SSCMReflections;

/// <summary>
/// The twin of <c>CopyCubeFaceConstants</c> in <c>SSCMReflections/Cube.slang</c>: what the copy of a capture view into
/// its face of the cube reads and writes.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct CopyCubeFaceConstants
{
    /// <summary>
    /// The lit picture of the capture view.
    /// </summary>
    public uint Picture;

    /// <summary>
    /// The depth of the capture view's prepass.
    /// </summary>
    public uint Depth;

    /// <summary>
    /// The cube: the light in nits, and in the alpha the distance in metres.
    /// </summary>
    public uint Cube;

    /// <summary>
    /// The face of the cube, in the order +X, -X, +Y, -Y, +Z, -Z.
    /// </summary>
    public uint Face;

    /// <summary>
    /// The nits of a value of 1 in the picture: 1 / the view's exposure.
    /// </summary>
    public float NitsPerUnit;

    /// <summary>
    /// Metres from the capture view to its near plane.
    /// </summary>
    public float Near;
}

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
