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
    /// The least light that reaches every surface from all around, which no occlusion takes away, as a part of the
    /// light that the eye's adaptation shows as middle grey: a diffuse surface reflects at least its colour times this
    /// light, so no surface is ever pitch black, in the sun as in a dark room. As the Source engine's env_ambient_light,
    /// it lifts what is darker than it and leaves what is brighter as it is. A volume's ambient light takes its place
    /// where one is.
    /// </summary>
    /// <remarks>
    /// The adaptation is the auto exposure of the frame before (<see cref="AdaptedExposure"/>); without an auto
    /// exposure gem, middle grey is the light that the camera's <see cref="Ev100"/> shows as 0.18. The floor follows the
    /// adaptation and does not lead it: where the floor is all the light of a view, the adaptation brightens until it
    /// stops at its range, as it would in the dark, and the floor stays this part of middle grey.
    /// </remarks>
    public float AmbientFloor { get; set; } = 0.05f;

    /// <summary>
    /// Bevy's contact shadows of the sun or the moon: the steps that a ray from each pixel takes through the depth
    /// towards the light, to find the shadows where two surfaces meet that the shadow map is too coarse to hold, such
    /// as a seam of a roof. 0 has none.
    /// </summary>
    public int ContactShadowSteps { get; set; } = 16;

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
