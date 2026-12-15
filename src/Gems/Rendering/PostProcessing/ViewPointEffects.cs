using Magic.Graphics.Api;
using Magic.Media;

namespace Magic.PostProcessing;

/// <summary>
/// The point effects that one view sees: a row for each effect material of each volume in sight, with where the
/// volume is and the params of the material.
/// </summary>
/// <remarks>
/// A view keeps the same one from frame to frame. The rows of one effect shader are together, the lowest priority
/// first, and in the order of the world where two have the same. The gem that applies an effect gives its shader the
/// rows that <see cref="Find"/> returns, and declares a read of <see cref="Rows"/> on the pass.
/// </remarks>
public sealed class ViewPointEffects
{
    /// <summary>
    /// The rows, or none when the view sees no point effect.
    /// </summary>
    public GpuBuffer Rows { get; internal set; }

    /// <summary>
    /// The effect shader of each row, which the volume effects step writes.
    /// </summary>
    internal List<ulong> Shaders { get; } = [];

    /// <summary>
    /// The rows, as <see cref="Rows"/> holds them, which the volume effects step writes.
    /// </summary>
    internal List<byte> Bytes { get; } = [];

    /// <summary>
    /// Finds the rows of the effect whose struct <paramref name="effect"/> declares. The count is 0 when the view
    /// sees none.
    /// </summary>
    public GpuPointEffects Find(Handle<Shader> effect)
    {
        int first = Shaders.IndexOf(effect.Id);
        if (first < 0)
            return default;

        int count = 1;
        while (first + count < Shaders.Count && Shaders[first + count] == effect.Id)
        {
            count++;
        }

        return new GpuPointEffects
        {
            Rows = Rows.Id,
            First = (uint)first,
            Count = (uint)count,
        };
    }

    internal void Clear()
    {
        Rows = GpuBuffer.None;
        Shaders.Clear();
        Bytes.Clear();
    }
}
