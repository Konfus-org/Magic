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

    public float ShadowDepthBias;

    public float ShadowNormalBias;

    /// <summary>
    /// The row of the directional light, without the views of its shadow, which a gem adds.
    /// </summary>
    public static GpuDirectionalLight Create(in Sun sun) =>
        new()
        {
            // premultiply color by illuminance
            Color = new Vector4(sun.Illuminance, 1),
            // direction is negated to be ready for N.L
            DirectionToLight = sun.DirectionToLight,
            ShadowDepthBias = DefaultShadowDepthBias,
            ShadowNormalBias = DefaultShadowNormalBias,
        };
}
