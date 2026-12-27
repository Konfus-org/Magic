namespace Magic.DeferredRendering;

/// <summary>
/// The level of detail that the culling picks.
/// </summary>
public sealed class DeferredRenderingSettings
{
    /// <summary>
    /// The most pixels on screen that a level of detail may be off from its mesh. A larger value picks coarser levels
    /// nearer the camera.
    /// </summary>
    /// <remarks>
    /// A mesh with many small triangles can draw a level whose error is more than this value: the culling also takes a
    /// coarser level while a level has more triangles than its pixels can show. A mesh with a proxy does not take this
    /// rule.
    /// </remarks>
    public float DetailTolerance { get; set; } = 1;
}
