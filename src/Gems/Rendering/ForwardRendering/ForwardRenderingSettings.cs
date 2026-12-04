using System.ComponentModel;
using System.Drawing;
using Magic.Configuration;

namespace Magic.ForwardRendering;

/// <summary>
/// The size of the picture, the camera's exposure and the light of a world that has no other.
/// </summary>
[Category("Rendering")]
public sealed class ForwardRenderingSettings : ISettings
{
    /// <summary>
    /// The size of the picture in pixels. At 0 0, it is the size of the window, or 1280 by 720 without a window.
    /// </summary>
    public Size Resolution { get; set; }

    /// <summary>
    /// The part of the picture's size that the world draws at, 0 to 1, when a gem that upscales asks for none. At 0,
    /// it is the largest size that fits in 1920 by 1080.
    /// </summary>
    public float RenderScale { get; set; } = 1;

    /// <summary>
    /// The vertical field of view in degrees of a camera that draws into the window, when more than 0. At 0 each
    /// camera keeps its own.
    /// </summary>
    public float FieldOfView { get; set; }

    /// <summary>
    /// The camera's exposure value at ISO 100, as Bevy's <c>Exposure</c>. 9.7 matches Blender's default exposure.
    /// </summary>
    public float Ev100 { get; set; } = 9.7f;

    /// <summary>
    /// The light that reaches every surface from all around, in nits, as Bevy's <c>AmbientLight</c>. 0 for none, as the
    /// sky and the light that bounces light the world.
    /// </summary>
    public float AmbientLuminance { get; set; }

    /// <summary>
    /// The least light that reaches every surface from all around, in nits, when
    /// <see cref="IsAmbientFloorAdapted"/> is off: a diffuse surface reflects at least its colour times this light,
    /// and no occlusion takes it away. As the Source engine's env_ambient_light, it is one light that does not change
    /// with the eye's adaptation, and it lifts what is darker than it and leaves what is brighter as it is. A
    /// volume's ambient light takes its place where one is.
    /// </summary>
    /// <remarks>
    /// The default is 0.05 of the light that the eye shows as middle grey when its adaptation is at its dark limit
    /// (3.97 nits, with the camera at <see cref="Ev100"/> 9.7 and the auto exposure's defaults). In daylight this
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
    /// Bevy's contact shadows of the sun or the moon: the steps that a ray from each pixel takes through the depth
    /// towards the light, to find the shadows where two surfaces meet that the shadow map is too coarse to hold, such
    /// as a seam of a roof. 0 has none.
    /// </summary>
    public int ContactShadowSteps { get; set; } = 8;

    /// <summary>
    /// The metres that a contact shadow's ray reaches towards the light.
    /// </summary>
    public float ContactShadowLength { get; set; } = 0.3f;

    /// <summary>
    /// The metres that each depth of the picture counts as thick for the contact shadows: a ray that passes further
    /// behind a surface than this passes it.
    /// </summary>
    public float ContactShadowThickness { get; set; } = 0.1f;

    /// <summary>
    /// The colour of <see cref="AmbientFloor"/>.
    /// </summary>
    public Assets.Color AmbientFloorColor { get; set; } = new(1, 1, 1);

    /// <summary>
    /// Metres at which the <c>ForwardRendering.Depth</c> debug view turns black.
    /// </summary>
    [Category("ForwardRendering")]
    public float DepthViewFar { get; set; } = 100;
}
