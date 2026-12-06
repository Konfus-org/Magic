using Magic.Graphics;

namespace Magic.ForwardRendering;

/// <summary>
/// What the rendering gems report when the frame's upload ring is full.
/// </summary>
public static class Uploads
{
    /// <summary>
    /// Fails <paramref name="frame"/> with <see cref="RenderFailure.Resource"/>: <paramref name="what"/> did not
    /// happen, as the upload ring has no room. The rows are sent again in a later frame.
    /// </summary>
    public static void FailUpload(this in RenderFrame frame, string what) =>
        frame.Fail(RenderFailure.Resource, what, "the upload ring has no room.");
}
