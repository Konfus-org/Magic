using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Worlds;

namespace Magic.DeferredRendering;

/// <summary>
/// The twin of <c>GpuDirectionalLight</c> in <c>DeferredRendering/Lights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuDirectionalLight
{
    /// <summary>
    /// The metres that a receiver moves towards the light before its shadow test: Bevy's
    /// <c>DirectionalLight::DEFAULT_SHADOW_DEPTH_BIAS</c>.
    /// </summary>
    public const float DefaultShadowDepthBias = 0.02f;

    /// <summary>
    /// The texels that a receiver moves along its normal before its shadow test, before the shading's sqrt(2) for a
    /// diagonal: Bevy's <c>DirectionalLight::DEFAULT_SHADOW_NORMAL_BIAS</c>.
    /// </summary>
    public const float DefaultShadowNormalBias = 1.8f;

    public Vector4 Color;

    public Vector3 DirectionToLight;

    public uint Flags;

    public float SoftShadowSize;

    public float ShadowDepthBias;

    public float ShadowNormalBias;

    public uint Pad0;

    public uint Pad1;

    public uint Pad2;

    public uint Pad3;

    /// <summary>
    /// The row of the directional light, without the views of its shadow, which a gem adds.
    /// </summary>
    public static GpuDirectionalLight From(in Sun sun) =>
        new()
        {
            // premultiply color by illuminance
            Color = new Vector4(sun.Illuminance, 1),
            // direction is negated to be ready for N.L
            DirectionToLight = sun.DirectionToLight,
            Flags = 0,
            ShadowDepthBias = DefaultShadowDepthBias,
            ShadowNormalBias = DefaultShadowNormalBias,
            // Metres of penumbra radius for each metre from the caster to the receiver, as Godot's softshadow_angle:
            // the tangent of half the disc's angle, as the penumbra is as wide as the whole disc is.
            SoftShadowSize = MathF.Tan(sun.AngularSize / 2),
        };
}
