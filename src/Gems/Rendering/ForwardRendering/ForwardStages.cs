using Magic.Graphics;

namespace Magic.ForwardRendering;

/// <summary>
/// The stages of a view's frame, in the order that they run. Each rendering gem records its passes in the stage of
/// its work, whichever gem's step runs first.
/// </summary>
public static class ForwardStages
{
    /// <summary>
    /// What makes data that the culling, the prepass and the shadows read in the same frame, such as the bake of an
    /// impostor's atlases.
    /// </summary>
    public static readonly RenderStage Prepare = new(5);

    /// <summary>
    /// The culling of the instances that the last frame's depth showed.
    /// </summary>
    public static readonly RenderStage CullEarly = new(10);

    /// <summary>
    /// The prepass of the instances that the early culling kept.
    /// </summary>
    public static readonly RenderStage PrepassEarly = new(20);

    /// <summary>
    /// The depth pyramid of this frame's early prepass.
    /// </summary>
    public static readonly RenderStage DepthPyramid = new(30);

    /// <summary>
    /// The culling, against this frame's depth pyramid, of the instances that the early culling left out.
    /// </summary>
    public static readonly RenderStage CullLate = new(40);

    /// <summary>
    /// The prepass of the instances that the late culling kept.
    /// </summary>
    public static readonly RenderStage PrepassLate = new(50);

    /// <summary>
    /// What makes the views of the lights from this frame's whole prepass: the cascades of the sun fitted to its depth,
    /// and the culling of each light's view.
    /// </summary>
    public static readonly RenderStage ShadowSetup = new(55);

    /// <summary>
    /// The shadow maps and the other views of the lights.
    /// </summary>
    public static readonly RenderStage Shadows = new(60);

    /// <summary>
    /// What reads the prepass and the lights before the shading: the ambient occlusion, the sky's light and the light
    /// that bounces.
    /// </summary>
    public static readonly RenderStage Lighting = new(70);

    /// <summary>
    /// The opaque surfaces, lit.
    /// </summary>
    public static readonly RenderStage Opaque = new(100);

    /// <summary>
    /// The sky, where no surface is.
    /// </summary>
    public static readonly RenderStage Sky = new(110);

    /// <summary>
    /// The screen-space reflections, over the opaque picture and the sky, before the surfaces that light goes through.
    /// </summary>
    public static readonly RenderStage Reflections = new(115);

    /// <summary>
    /// The surfaces that light goes through, over the opaque picture.
    /// </summary>
    public static readonly RenderStage Transmissive = new(120);

    /// <summary>
    /// The surfaces that blend over what is behind them.
    /// </summary>
    public static readonly RenderStage Transparent = new(130);

    /// <summary>
    /// The temporal anti-aliasing of the lit picture, which also upscales it.
    /// </summary>
    public static readonly RenderStage Resolve = new(150);

    /// <summary>
    /// The post effects, from the resolved picture to the picture for the display.
    /// </summary>
    public static readonly RenderStage PostEffects = new(170);

    /// <summary>
    /// The picture of each view, into its part of the window or its render texture.
    /// </summary>
    public static readonly RenderStage Output = new(200);

    /// <summary>
    /// The failures and the cover of a load, over the window.
    /// </summary>
    public static readonly RenderStage Banner = new(250);
}
