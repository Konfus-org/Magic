using Magic.Graphics.Graph;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// The stages of the culling's phases, between Core's <see cref="RenderStage.Prepare"/> and
/// <see cref="RenderStage.Output"/>.
/// </summary>
/// <remarks>
/// The renderer's prepass stages lie between them. A gem that records in one of these phases uses its stage.
/// </remarks>
public static class CullStage
{
    /// <summary>
    /// Work that the culling and the draws of this frame read, such as the atlases of a gem's impostors.
    /// </summary>
    public static readonly RenderStage Inputs = new(5);

    /// <summary>
    /// The culling of the instances that the last frame's depth showed.
    /// </summary>
    public static readonly RenderStage Early = new(10);

    /// <summary>
    /// The depth pyramid of this frame's early prepass.
    /// </summary>
    public static readonly RenderStage DepthPyramid = new(30);

    /// <summary>
    /// The culling, against this frame's depth pyramid, of the instances that the early culling left out.
    /// </summary>
    public static readonly RenderStage Late = new(40);

    /// <summary>
    /// What makes the views of the lights from this frame's whole prepass: the views written on the GPU from its
    /// depth, and the culling of each view.
    /// </summary>
    public static readonly RenderStage LightViewSetup = new(55);

    /// <summary>
    /// The draws of the views of the lights, and of the other views of the world.
    /// </summary>
    public static readonly RenderStage LightViews = new(60);

    /// <summary>
    /// The depth pyramid of this frame's whole prepass, which the next frame's early culling reads.
    /// </summary>
    /// <remarks>
    /// It is after the picture is drawn.
    /// </remarks>
    public static readonly RenderStage NextDepthPyramid = new(170);
}
