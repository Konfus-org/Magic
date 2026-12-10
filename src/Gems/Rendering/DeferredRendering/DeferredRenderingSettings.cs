using System.ComponentModel;
using Magic.Graphics;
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
    /// The least light that reaches every surface from all around, in nits, when
    /// <see cref="IsAmbientFloorAdapted"/> is off: a diffuse surface reflects at least its colour times this light,
    /// and no occlusion takes it away. As the Source engine's env_ambient_light, it is one light that does not change
    /// with the eye's adaptation, and it lifts what is darker than it and leaves what is brighter as it is. An
    /// ambient light that a gem writes takes its place where there is one.
    /// </summary>
    /// <remarks>
    /// The default is 0.05 of the light that the eye shows as middle grey when its adaptation is at its dark limit
    /// (3.97 nits, with the camera at <see cref="ViewSettings.Ev100"/> 9.7 and the auto exposure's defaults). In daylight this
    /// floor is too dark to see, so a shadow is then pitch black.
    /// </remarks>
    public float AmbientFloor { get; set; } = 0.2f;

    /// <summary>
    /// Makes the floor follow the eye's adaptation, so that no shadow is pitch black at any light: the floor is 0.15
    /// of the light that the auto exposure of the frame before shows as middle grey (<see cref="AdaptedExposure"/>),
    /// in the colour of <see cref="AmbientFloorColor"/>. The dark parts of the picture then move for as long as the
    /// eye adapts. Off, the floor is the fixed <see cref="AmbientFloor"/>, which the visual tests measure against.
    /// </summary>
    public bool IsAmbientFloorAdapted { get; set; } = true;

    /// <summary>
    /// The colour of <see cref="AmbientFloor"/>.
    /// </summary>
    public Media.Color AmbientFloorColor { get; set; } = new(1, 1, 1);
}
