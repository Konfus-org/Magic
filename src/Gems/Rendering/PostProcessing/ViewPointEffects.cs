using Magic.Graphics.Api;
using Magic.Media;

namespace Magic.PostProcessing;

/// <summary>
/// The point effects that one view sees: a row for each effect material of each volume in sight, with where the
/// volume is and the params of the material, and a row for each Core <see cref="Ecs.Components.Ambiance"/> with a
/// volume in sight.
/// </summary>
/// <remarks>
/// A view keeps the same one from frame to frame. The rows of one effect shader are together, the lowest priority
/// first, and in the order of the world where two have the same. The gem that applies an effect gives its shader the
/// rows that <see cref="Find"/> returns, and declares a read of <see cref="Rows"/> on the pass.
/// </remarks>
public sealed class ViewPointEffects
{
    /// <summary>
    /// The key of the rows of Core's <see cref="Ecs.Components.Ambiance"/> components in <see cref="Shaders"/>: no
    /// shader has it, as 0 is the id of no asset (<see cref="AssetHandle{T}.None"/>).
    /// </summary>
    internal const ulong AmbianceRows = 0;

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
    public GpuPointEffects Find(AssetHandle<Shader> effect) => FindRows(effect.Id);

    /// <summary>
    /// Finds the rows of the shader whose id is <paramref name="shader"/>, or of <see cref="AmbianceRows"/>.
    /// </summary>
    internal GpuPointEffects FindRows(ulong shader)
    {
        int first = Shaders.IndexOf(shader);
        if (first < 0)
            return default;

        int count = 1;
        while (first + count < Shaders.Count && Shaders[first + count] == shader)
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
