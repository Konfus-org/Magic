using System.Drawing;
using System.Numerics;

namespace Magic.Graphics.Views;

/// <summary>
/// A view that a gem asks the frame to draw for its own use, such as a face of a cube around the camera: a perspective
/// view at a place, which the world draws into as into a camera's view, and which the window does not show.
/// </summary>
/// <remarks>
/// It uses the shadows, the exposure and the light of the view <see cref="OfView"/>, so it costs little more than its
/// pixels. The gem that asks for it takes its <see cref="Output.Picture"/>.
/// </remarks>
/// <param name="Position">Where the view stands in the world.</param>
/// <param name="Rotation">How the view is turned: it looks along its +Z, as a <c>Camera</c>.</param>
/// <param name="FieldOfView">The vertical field of view, in degrees.</param>
/// <param name="Size">The pixels of the picture.</param>
/// <param name="OfView">The camera's view whose shadows and light it uses, as <see cref="RenderView.Index"/>.</param>
public readonly record struct CaptureView(
    Vector3 Position,
    Quaternion Rotation,
    float FieldOfView,
    Size Size,
    int OfView
);

/// <summary>
/// The views that gems ask the frame to draw for their own use, after the views of the cameras.
/// </summary>
/// <remarks>
/// One feature makes it, once a frame, before the views.
/// </remarks>
/// <param name="Views">Each view, in the order that the frame draws them.</param>
public readonly record struct CaptureViews(ReadOnlyMemory<CaptureView> Views);
