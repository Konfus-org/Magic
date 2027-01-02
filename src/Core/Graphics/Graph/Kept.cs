using Magic.Graphics.Api;
using Magic.Graphics.Features;

namespace Magic.Graphics.Graph;

/// <summary>
/// A resource that stays from frame to frame, as
/// <see cref="RenderGraph.GetKept{TFrom}(in RenderFrame, in TextureDescription, in TFrom)"/> gives it.
/// </summary>
/// <param name="Resource">The resource, or none when it was not made.</param>
/// <param name="IsStale">
/// Whether the resource lacks what its feature makes, so that the feature fills it in this frame.
/// </param>
public readonly record struct Kept<T>(T Resource, bool IsStale)
    where T : struct;
