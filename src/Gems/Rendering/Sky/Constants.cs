using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.Sky;

/// <summary>
/// The twin of <c>FilteringConstants</c> in <c>Sky/EnvironmentFilter.slang</c>: Bevy's
/// <c>FilteringConstants</c>, with the heap ids and the sizes of the filter's input and output.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct FilteringConstants
{
    public uint SampleCount;
    public float Roughness;
    public uint InputTexture;
    public uint InputSampler;
    public uint InputFaceSize;
    public uint InputLevels;
    public uint OutputTexture;
    public uint OutputFaceSize;
}

/// <summary>
/// The twin of <c>SkyConstants</c> in <c>Sky/ProceduralSky.slang</c>: Godot's uniforms, the light, and the cube.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SkyConstants
{
    public Vector3 SkyTopColor;
    public float InvSkyCurve;
    public Vector3 SkyHorizonColor;
    public float InvGroundCurve;
    public Vector3 GroundBottomColor;

    /// <summary>
    /// The cosine of the angle from the light at which its halo starts.
    /// </summary>
    public float SunAngleMax;

    public Vector3 GroundHorizonColor;
    public float InvSunCurve;

    /// <summary>
    /// The unit direction towards the light.
    /// </summary>
    public Vector3 Light0Direction;

    /// <summary>
    /// The half angle of the light's disc, in radians.
    /// </summary>
    public float Light0Size;

    /// <summary>
    /// The light's colour with a luminance of 1.
    /// </summary>
    public Vector3 Light0Color;

    public uint Light0Enabled;

    /// <summary>
    /// The luminance of the light's disc, in nits.
    /// </summary>
    public Vector3 Light0Luminance;

    public float Exposure;

    /// <summary>
    /// Nits for a colour of 1.
    /// </summary>
    public float LuminanceMultiplier;

    /// <summary>
    /// The environment that the filter reads. The sky cube is its level 0.
    /// </summary>
    public uint Cube;

    /// <summary>
    /// Texels along an edge of a face of the sky cube.
    /// </summary>
    public uint FaceSize;
}
