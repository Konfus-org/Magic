using System.Numerics;

namespace Magic.Graphics.Views;

/// <summary>
/// How a gem that resolves asks the views to draw, which it makes once a frame: the jitter of this frame's
/// projection, and the part of the picture's size that the world draws at.
/// </summary>
/// <param name="Offset">The jitter in pixels, each axis from -0.5 to 0.5.</param>
/// <param name="RenderScale">The part of the output's size that the world draws at; 1 when it does not upscale.</param>
/// <param name="MipBias">What the materials add to the level of each texture sample.</param>
public readonly record struct TemporalJitter(Vector2 Offset, float RenderScale, float MipBias);
