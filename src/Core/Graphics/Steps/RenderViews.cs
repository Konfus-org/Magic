using System.Drawing;

namespace Magic.Graphics.Steps;

/// <summary>
/// How many views the frame draws: each a camera drawn into a part of the window or into a render texture. One step
/// makes it, once a frame. Each step that takes it, and each step that takes what such a step made, runs once for each
/// view, in the views' order, and tells its view by <see cref="RenderFrame.View"/>. Every other step runs once a frame.
/// A frame in which no step makes it has one view.
/// </summary>
/// <param name="Count">How many views the frame draws.</param>
/// <param name="Window">The size of the picture that the views of the window are parts of.</param>
internal readonly record struct RenderViews(int Count, Size Window);
