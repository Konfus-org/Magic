namespace Magic.Graphics.Graph;

/// <summary>
/// A pass's use of an image: its index among the view's images, and the number of the write, or 0 for a read.
/// </summary>
internal readonly record struct ImageUse(int Image, uint Write);
