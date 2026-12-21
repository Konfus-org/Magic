using System.Numerics;

namespace Magic.Graphics.Views;

/// <summary>
/// How a gem that resolves asks a view to draw: the jitter of this frame's projection, and the bias of its textures.
/// </summary>
/// <param name="Offset">The jitter in pixels, each axis from -0.5 to 0.5.</param>
/// <param name="MipBias">What the materials add to the level of each texture sample.</param>
public readonly record struct TemporalJitter(Vector2 Offset, float MipBias);
