using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.DeferredRendering;

/// <summary>
/// A point, spot or rect light of the world, at its index in <see cref="WorldLights.List"/>: the twin of
/// <c>GpuLight</c> in <c>DeferredRendering/Lights.slang</c>.
/// </summary>
/// <remarks>
/// The members that are not fields read the row as the shaders read it, so the CPU and the GPU see the same light.
/// </remarks>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuLight
{
    /// <summary>
    /// The metres from a point or spot light, or from the centre of a rect light, at which a view of its casters
    /// starts, which the light rows hold for the shading's depth test.
    /// </summary>
    /// <remarks>
    /// What is nearer to the light casts no shadow. Bevy's <c>PointLight::DEFAULT_SHADOW_MAP_NEAR_Z</c> is 0.1. At 0.1
    /// m, the body of a lantern around its own light cast no shadow, and the parts of it that were farther cast thin
    /// pieces of one. With 32-bit depth and the far plane at 0, the nearer start costs no precision that shows.
    /// </remarks>
    public const float DefaultShadowMapNearZ = 0.02f;

    /// <summary>
    /// A spot light's direction (x, z), spot scale and spot offset; a point light's lower right 2x2 of its cube face
    /// projection; a rect light's rotation, as a quaternion.
    /// </summary>
    public Vector4 LightCustomData;

    /// <summary>
    /// The colour times the intensity, and 1 over the square of the metres that the light reaches.
    /// </summary>
    /// <remarks>
    /// A rect light holds its colour times its luminance in nits, and its height in metres.
    /// </remarks>
    public Vector4 ColorInverseSquareRange;

    /// <summary>
    /// The position in the world, and the metres from the bulb's centre to its surface.
    /// </summary>
    /// <remarks>
    /// A rect light holds its width in metres in place of the bulb.
    /// </remarks>
    public Vector4 PositionRadius;
    public uint Flags;
    public float ShadowDepthBias;
    public float ShadowNormalBias;

    /// <summary>
    /// The tangent of the angle from a spot light's axis to its edge; 0 for a point light.
    /// </summary>
    public float SpotLightTanAngle;

    /// <summary>
    /// The size of the light that softens its shadow: the metres from the centre of a point or spot light's bulb to its
    /// surface, and the radius in metres of a disc with the area of a rect light.
    /// </summary>
    public float SoftShadowSize;
    public float ShadowMapNearZ;
    public uint Pad0;

    /// <summary>
    /// Metres that its light reaches.
    /// </summary>
    public float Range;

    /// <summary>
    /// The bit of <see cref="Flags"/> of a light that casts shadows: <c>POINT_LIGHT_FLAGS_SHADOWS_ENABLED_BIT</c>.
    /// </summary>
    internal const uint ShadowsEnabled = 1u << 0;

    /// <summary>
    /// The bit of <see cref="Flags"/> of a spot light that shines down, whose direction has a negative y:
    /// <c>POINT_LIGHT_FLAGS_SPOT_LIGHT_Y_NEGATIVE</c>.
    /// </summary>
    internal const uint SpotLightYNegative = 1u << 1;

    /// <summary>
    /// The bit of <see cref="Flags"/> of a rect light: <c>POINT_LIGHT_FLAGS_RECT_LIGHT_BIT</c>.
    /// </summary>
    internal const uint RectLight = 1u << 6;

    /// <summary>
    /// Its position in the world.
    /// </summary>
    public readonly Vector3 Position => new(PositionRadius.X, PositionRadius.Y, PositionRadius.Z);

    /// <summary>
    /// The direction that a spot light shines in, as <c>get_spot_direction</c> gives it; zero for a point light.
    /// </summary>
    public readonly Vector3 Direction
    {
        get
        {
            if (!IsSpot)
                return Vector3.Zero;

            // The row holds x and z. The length of the direction is 1, which gives y, and the flag gives its sign.
            float x = LightCustomData.X;
            float z = LightCustomData.Y;
            float y = MathF.Sqrt(MathF.Max(0, 1 - (x * x) - (z * z)));

            return new Vector3(x, (Flags & SpotLightYNegative) != 0 ? -y : y, z);
        }
    }

    /// <summary>
    /// Radians from a spot light's axis to its edge; 0 for a point light.
    /// </summary>
    /// <remarks>
    /// The tangent of an angle of 90 degrees or more is below 0, so the arc tangent gets half a turn there.
    /// </remarks>
    public readonly float OuterAngle =>
        SpotLightTanAngle < 0 ? MathF.Atan(SpotLightTanAngle) + MathF.PI : MathF.Atan(SpotLightTanAngle);

    /// <summary>
    /// Whether it casts shadows.
    /// </summary>
    public readonly bool CastsShadows => (Flags & ShadowsEnabled) != 0;

    public readonly bool IsSpot => SpotLightTanAngle != 0;

    public readonly bool IsRect => (Flags & RectLight) != 0;
}
