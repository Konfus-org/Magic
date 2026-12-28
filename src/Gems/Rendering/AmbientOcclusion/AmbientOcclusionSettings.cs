namespace Magic.AmbientOcclusion;

/// <summary>
/// The reach and the strength of the ambient occlusion.
/// </summary>
/// <remarks>
/// The settings and their defaults are those of <c>FfxCacaoSettings</c> and <c>FFX_CACAO_DEFAULT_SETTINGS</c> in
/// sdk/include/FidelityFX/host/ffx_cacao.h of the FidelityFX SDK
/// (https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK), version 1.1.4, commit c6efa6bf (CACAO 1.4), MIT
/// (THIRD-PARTY-NOTICES.md).
/// </remarks>
public sealed class AmbientOcclusionSettings
{
    /// <summary>
    /// The metres of the sphere around a point in which a surface occludes its ambient light, more than 0.
    /// </summary>
    public float Radius { get; set; } = 1.2f;

    /// <summary>
    /// The strength of the occlusion, <c>shadowMultiplier</c>: 0 gives none.
    /// </summary>
    public float Strength { get; set; } = 1;

    /// <summary>
    /// The power that the visibility is raised to before the blur, <c>shadowPower</c>.
    /// </summary>
    public float Power { get; set; } = 1.5f;

    /// <summary>
    /// The most occlusion before <see cref="Power"/>, <c>shadowClamp</c>, from 0 to 1.
    /// </summary>
    public float MaxOcclusion { get; set; } = 0.98f;

    /// <summary>
    /// Limits the occlusion of a surface by itself, <c>horizonAngleThreshold</c>.
    /// </summary>
    public float HorizonAngleThreshold { get; set; } = 0.06f;

    /// <summary>
    /// The metres from the camera at which the occlusion starts to fade out.
    /// </summary>
    public float FadeOutFrom { get; set; } = 50;

    /// <summary>
    /// The metres from the camera at which no occlusion is left, more than <see cref="FadeOutFrom"/>.
    /// </summary>
    public float FadeOutTo { get; set; } = 300;

    /// <summary>
    /// How well the blur keeps to the edges, from 0 to 1.
    /// </summary>
    public float Sharpness { get; set; } = 0.98f;

    /// <summary>
    /// The strength of the occlusion by the pixels side by side, <c>detailShadowStrength</c>.
    /// </summary>
    public float DetailStrength { get; set; } = 0.5f;
}
