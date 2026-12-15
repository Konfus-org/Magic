using Magic.Graphics.Graph;

namespace Magic.DeferredRendering;

/// <summary>
/// The stages of the renderer's phases, between Core's <see cref="RenderStage.Prepare"/> and
/// <see cref="RenderStage.Output"/>. A gem that records in one of these phases uses its stage.
/// </summary>
public static class DeferredStage
{
    /// <summary>
    /// The prepass of the instances that the early culling kept.
    /// </summary>
    public static readonly RenderStage PrepassEarly = new(20);

    /// <summary>
    /// The prepass of the instances that the late culling kept.
    /// </summary>
    public static readonly RenderStage PrepassLate = new(50);

    /// <summary>
    /// What reads the prepass and the lights before the shading: the light inputs of the surfaces, such as their
    /// occlusion and the parts of each light that reach them.
    /// </summary>
    public static readonly RenderStage Lighting = new(70);

    /// <summary>
    /// The opaque surfaces, lit.
    /// </summary>
    public static readonly RenderStage Opaque = new(100);

    /// <summary>
    /// What draws where no surface is.
    /// </summary>
    public static readonly RenderStage Background = new(110);

    /// <summary>
    /// The reflections that read the lit picture, over the opaque picture and the background, before the surfaces that
    /// light goes through.
    /// </summary>
    public static readonly RenderStage Reflections = new(115);

    /// <summary>
    /// The surfaces that light goes through, over the opaque picture.
    /// </summary>
    public static readonly RenderStage Transmissive = new(120);

    /// <summary>
    /// The resolve of the lit picture, which can also upscale it.
    /// </summary>
    public static readonly RenderStage Resolve = new(150);
}
