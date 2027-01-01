using System.Drawing;
using Magic.Graphics.Views;

namespace Magic.Graphics.Features;

/// <summary>
/// How many views the frame draws: each a camera drawn into a section of the window or into a render texture.
/// </summary>
/// <remarks>
/// One step makes it, once a frame. Each step that takes it, and each step that takes what such a step made, runs once
/// for each view, in the views' order, and tells its view by <see cref="RenderFrame.View"/>. Every other step runs once
/// a frame. A frame in which no step makes it has one view.
/// </remarks>
/// <param name="Count">How many views the frame draws.</param>
/// <param name="Window">The size of the picture that the views of the window are parts of.</param>
/// <param name="RenderScale">
/// The part of its output's size that each view draws the world at, on each axis: more than 0 and at most 1. Under 1,
/// a gem that resolves, or else the output, upscales the view's picture.
/// </param>
/// <param name="Filter">
/// How the picture gets larger. With <see cref="UpscalingFilter.Nearest"/>, a gem that resolves leaves each view as
/// it is, so its pixels stay hard.
/// </param>
public readonly record struct RenderViews(int Count, Size Window, float RenderScale, UpscalingFilter Filter);
