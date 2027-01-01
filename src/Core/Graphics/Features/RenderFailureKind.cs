namespace Magic.Graphics.Features;

/// <summary>
/// What failed in a frame, as told to <see cref="RenderFrame.Fail"/>.
/// </summary>
/// <remarks>
/// The frame goes on without it.
/// </remarks>
public enum RenderFailureKind : byte
{
    /// <summary>
    /// A part of the frame that is not recorded, or a gem's whole part of it.
    /// </summary>
    Pass,

    /// <summary>
    /// A texture, buffer or other GPU resource that the frame did not get.
    /// </summary>
    Resource,

    /// <summary>
    /// A shader that did not build.
    /// </summary>
    Shader,
}
