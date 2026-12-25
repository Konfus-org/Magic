using System.Drawing;
using Magic.Graphics.Api;
using Magic.Graphics.Views;

namespace Magic.Graphics.Output;

/// <summary>
/// The picture of a view, which the output shows.
/// </summary>
/// <remarks>
/// The gem that lights the view makes it. A gem that changes the picture takes it and makes it again, in the order of
/// the project's gems: a resolve, then the post effects.
/// </remarks>
/// <param name="Hdr">The picture in HDR, with the camera's exposure.</param>
/// <param name="Size">
/// The size of <paramref name="Hdr"/>: the view's <see cref="RenderView.Size"/>, or its
/// <see cref="RenderView.OutputSize"/> after a resolve.
/// </param>
/// <param name="Display">
/// The picture for the display, which Core's output encodes for the window as <paramref name="Mode"/> says. A post
/// effects gem makes it: tonemapped, linear, at the view's <see cref="RenderView.OutputSize"/>. The gem that lights
/// the view makes it for a debug view of data, which shows as it is. Null while no gem made it. A gem that makes the
/// picture again keeps a display picture that it did not make.
/// </param>
/// <param name="Mode">How the output encodes <paramref name="Display"/>.</param>
public readonly record struct Picture(
    GpuTexture Hdr,
    Size Size,
    GpuTexture? Display = null,
    OutputMode Mode = OutputMode.Display
);
