using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.ProceduralSky;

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
    /// The light's color with a luminance of 1.
    /// </summary>
    public Vector3 Light0Color;

    public uint Light0Enabled;

    /// <summary>
    /// The luminance of the light's disc, in nits.
    /// </summary>
    public Vector3 Light0Luminance;

    public float Exposure;

    /// <summary>
    /// Nits for a color of 1.
    /// </summary>
    public float LuminanceMultiplier;

    /// <summary>
    /// The environment that the filter reads, whose level 0 is the sky cube.
    /// </summary>
    public GpuTexture Cube;

    /// <summary>
    /// Texels along an edge of a face of the sky cube.
    /// </summary>
    public uint FaceSize;
}
