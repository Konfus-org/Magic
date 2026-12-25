using System.Collections.Immutable;

namespace Magic.Graphics.Api;

/// <summary>
/// What a draw pass draws into: up to 8 colour targets of one size, and a depth target or none.
/// </summary>
public readonly record struct GpuRenderTargets
{
    public GpuRenderTargets() { }

    /// <summary>
    /// The colour targets, when there is more than one.
    /// </summary>
    /// <remarks>
    /// A pass that draws into one target sets <see cref="Color"/> instead: it makes no array.
    /// </remarks>
    public ImmutableArray<GpuTarget> Colors { get; init; } = [];

    /// <summary>
    /// The only colour target of the pass, or none.
    /// </summary>
    /// <remarks>
    /// A pass sets this or <see cref="Colors"/>, not both.
    /// </remarks>
    public GpuTarget? Color { get; init; }

    /// <summary>
    /// How many colour targets the pass has.
    /// </summary>
    public int ColorCount => Color is null ? Colors.Length : 1;

    public GpuTarget? Depth { get; init; }

    /// <summary>
    /// The colour target at <paramref name="index"/>, below <see cref="ColorCount"/>.
    /// </summary>
    public GpuTarget GetColorTarget(int index) => Color is { } only ? only : Colors[index];
}
