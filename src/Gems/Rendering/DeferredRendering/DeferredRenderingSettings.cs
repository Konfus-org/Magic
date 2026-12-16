using System.ComponentModel;
using Magic.Graphics.Views;
using Magic.Projects;

namespace Magic.DeferredRendering;

/// <summary>
/// The light of a world that has no other: the ambient light and the ambient floor.
/// </summary>
[Category("Rendering")]
public sealed class DeferredRenderingSettings : ISettings
{
    /// <summary>
    /// The light that reaches every surface from all around, in nits, as Bevy's <c>AmbientLight</c>. 0 for none, as the
    /// sky and the light that bounces light the world.
    /// </summary>
    public float AmbientLuminance { get; set; }

    /// <summary>
    /// The least light that reaches every surface from all around, in nits, when <see cref="IsAmbientFloorLit"/> is
    /// off: a diffuse surface reflects at least its colour times this light, which only the ambient occlusion darkens.
    /// As the Source engine's env_ambient_light, it lifts what is darker than it and leaves what is brighter as it is.
    /// An ambiance that a gem writes takes its place where there is one.
    /// </summary>
    /// <remarks>
    /// The default is 0.05 of the light that the eye shows as middle grey when its adaptation is at its dark limit
    /// (3.97 nits, with the camera at <see cref="ViewSettings.Ev100"/> 9.7 and the auto exposure's defaults). In
    /// daylight this floor is too dark to see, so a shadow is then pitch black.
    /// </remarks>
    public float AmbientFloor { get; set; } = 0.2f;

    /// <summary>
    /// Makes the floor follow the world's light, as the light that bounces does: the floor is
    /// <see cref="AmbientFloorShare"/> of the light that the brightest directional light gives the ground, in the
    /// colour of <see cref="AmbientFloorColor"/>. By day it follows the sun, and at night the moon, so a night stays
    /// dark. Off, the floor is the fixed <see cref="AmbientFloor"/> everywhere, also in the volumes of an ambiance,
    /// which the visual tests measure against.
    /// </summary>
    public bool IsAmbientFloorLit { get; set; } = true;

    /// <summary>
    /// The nits of the floor for each lux that the world's light gives the ground, when <see cref="IsAmbientFloorLit"/>
    /// is on.
    /// </summary>
    /// <remarks>
    /// The default is 0.15 of the light that a level surface of albedo 0.2 reflects: 0.15 × 0.2 / π. A shadow in the
    /// open then shows as a dark shade, as with the eye's adaptation at middle grey on such a surface.
    /// </remarks>
    public float AmbientFloorShare { get; set; } = 0.0095f;

    /// <summary>
    /// The colour of <see cref="AmbientFloor"/>.
    /// </summary>
    public Media.Color AmbientFloorColor { get; set; } = new(1, 1, 1);
}
