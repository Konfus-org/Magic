using Magic.Graphics.Views;

namespace Magic.PostProcessing;

/// <summary>
/// One of Core's views with the effects of the world's volumes: the pixel effects and the camera effects that hold at
/// its camera, and the point effects that it sees.
/// </summary>
public readonly record struct CameraView
{
    /// <summary>
    /// Core's view: its targets, its row and its matrices.
    /// </summary>
    public required RenderView View { get; init; }

    /// <summary>
    /// The pixel effects and the camera effects that hold at the view's camera, for the gems that apply them.
    /// </summary>
    public required ViewCameraEffects CameraEffects { get; init; }

    /// <summary>
    /// The point effects of the volumes that the view sees, for the gems that apply them.
    /// </summary>
    public required ViewPointEffects PointEffects { get; init; }
}
