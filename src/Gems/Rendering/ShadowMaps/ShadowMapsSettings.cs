using System.ComponentModel;
using Magic.Configuration;

namespace Magic.ShadowMaps;

/// <summary>
/// The sizes of the shadow maps, the cascades of the sun and how many lights have a map. The defaults are Bevy's, but
/// for the reach of the sun's shadow, the smaller maps of the far cascades, and the casters that are too small to cast
/// in a cascade.
/// </summary>
[Category("ShadowMaps")]
public sealed class ShadowMapsSettings : ISettings
{
    /// <summary>
    /// Texels along an edge of each cascade of the sun and of each spot light's map, as Bevy's
    /// <c>DirectionalLightShadowMap</c>. A power of two keeps the cascades stable as the camera moves. Bevy's default
    /// is 2048: 1024 draws the cascades in half the time, and the penumbra filter hides the larger texels.
    /// </summary>
    public int DirectionalShadowMapSize { get; set; } = 1024;

    /// <summary>
    /// Texels along an edge of each of the six faces of a point light's cube, as Bevy's <c>PointLightShadowMap</c>.
    /// Bevy's default is 1024: the taps of a soft shadow read a map of 512 faster, and the penumbra filter hides the
    /// larger texels.
    /// </summary>
    public int PointShadowMapSize { get; set; } = 512;

    /// <summary>
    /// The cascades of the sun's shadow, 1 to 4. More cascades keep more texels near the camera.
    /// </summary>
    public int CascadeCount { get; set; } = 4;

    /// <summary>
    /// Texels along an edge of each far cascade's map, from <see cref="FirstFarCascade"/> on. A far cascade covers so
    /// much ground that a large map adds texels where the eye cannot see them. A power of two.
    /// </summary>
    public int FarCascadeShadowMapSize { get; set; } = 512;

    /// <summary>
    /// The first cascade, from 0, that has a map of <see cref="FarCascadeShadowMapSize"/>.
    /// </summary>
    public int FirstFarCascade { get; set; } = 2;

    /// <summary>
    /// The least radius of a caster's bounding sphere, as a part of the radius of a cascade, at which it casts in that
    /// cascade, as Unreal Engine's <c>r.Shadow.RadiusThreshold</c>. Smaller casters cast in the near cascades and not
    /// in the far ones, so a small prop stops casting at a distance while a tree and the terrain cast to the horizon.
    /// 0 lets every caster cast.
    /// </summary>
    public float CasterRadiusThreshold { get; set; } = 0.01f;

    /// <summary>
    /// Metres from the camera to the near bound of the first cascade. Nearer surfaces are not shadowed.
    /// </summary>
    public float MinimumDistance { get; set; } = 0.1f;

    /// <summary>
    /// Metres from the camera to the far bound of the last cascade. Farther surfaces are not shadowed.
    /// </summary>
    public float MaximumDistance { get; set; } = 1000;

    /// <summary>
    /// Fits the sun's cascades to the nearest and farthest depth that the view sees, between
    /// <see cref="MinimumDistance"/> and <see cref="MaximumDistance"/>, as Sample Distribution Shadow Maps do. The GPU
    /// fits them to the depth of the same frame, so a sudden move of the camera finds every surface in a cascade.
    /// </summary>
    public bool FitsCascadesToDepth { get; set; } = true;

    /// <summary>
    /// Gives the sun's shadow a penumbra that grows with the distance from the caster to the receiver, as Godot's
    /// directional soft shadow. Off, the edge keeps the least blur of Bevy's PCSS at any distance.
    /// </summary>
    public bool IsSunPenumbraOn { get; set; } = true;

    /// <summary>
    /// Metres towards the sun, from the receivers of a cascade, within which a caster keeps its own depth in the map, as
    /// Godot's <c>directional_shadow_pancake_size</c>. A caster farther towards the sun clamps to the near plane, and its
    /// penumbra is as narrow as that of a caster at this distance.
    /// </summary>
    public float SunCasterReach { get; set; } = 20;

    /// <summary>
    /// Metres from the camera to the far bound of the first cascade. The bounds of the cascades between it and
    /// <see cref="MaximumDistance"/> grow by the same factor each.
    /// </summary>
    public float FirstCascadeFarBound { get; set; } = 10;

    /// <summary>
    /// The point lights that cast shadows with a map, in the order of the scene's lights. The others are unshadowed.
    /// Each has six faces.
    /// </summary>
    public int MaxPointLightShadowMaps { get; set; } = 4;

    /// <summary>
    /// The spot lights that cast shadows with a map, in the order of the scene's lights. The others are unshadowed.
    /// </summary>
    public int MaxSpotLightShadowMaps { get; set; } = 8;
}
