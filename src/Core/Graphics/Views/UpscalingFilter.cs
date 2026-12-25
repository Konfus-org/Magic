namespace Magic.Graphics.Views;

/// <summary>
/// How a picture gets larger than the size that the world draws at.
/// </summary>
public enum UpscalingFilter
{
    /// <summary>
    /// A gem that resolves makes the larger picture from the frames before, which also smooths the edges.
    /// </summary>
    /// <remarks>
    /// With no such gem, it is <see cref="Linear"/>.
    /// </remarks>
    Temporal,

    /// <summary>
    /// The window blends the nearest pixels of the picture: a soft picture with smooth edges.
    /// </summary>
    Linear,

    /// <summary>
    /// The window repeats each pixel of the picture, and no gem smooths the edges: hard pixels.
    /// </summary>
    Nearest,
}
