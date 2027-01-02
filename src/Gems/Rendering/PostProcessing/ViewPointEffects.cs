using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Media;

namespace Magic.PostProcessing;

/// <summary>
/// The point effects that one view sees, as rows that a shader reads.
/// </summary>
/// <remarks>
/// <para>
/// There is a row for each effect material of each volume in sight, with where the volume is and the params of the
/// material, and a row for each Core <see cref="Resources.Components.Ambiance"/> with a volume in sight.
/// </para>
/// <para>
/// It holds for the features of its view in its frame. The rows of one effect shader are together, the lowest priority
/// first, and in the order of the world where two have the same. The gem that applies an effect gives its shader the
/// rows that <see cref="Find"/> returns, and declares a read of <see cref="Rows"/> on the pass.
/// </para>
/// </remarks>
public readonly record struct ViewPointEffects
{
    /// <summary>
    /// The key of the rows of Core's <see cref="Resources.Components.Ambiance"/> components, in place of an effect shader.
    /// </summary>
    /// <remarks>
    /// No shader has it, as 0 is the id of no asset (<see cref="AssetHandle{T}.None"/>).
    /// </remarks>
    internal const ulong AmbianceRows = 0;

    // The effect shader of each row.
    private readonly List<ulong> _shaders;

    internal ViewPointEffects(GpuBuffer rows, List<ulong> shaders)
    {
        Rows = rows;
        _shaders = shaders;
    }

    /// <summary>
    /// The rows, or none when the view sees no point effect.
    /// </summary>
    public GpuBuffer Rows { get; }

    /// <summary>
    /// Finds the rows of the effect whose struct <paramref name="effect"/> declares.
    /// </summary>
    /// <returns>
    /// The rows. Their count is 0 when the view sees none, and for a shader that is no asset.
    /// </returns>
    public GpuPointEffects Find(AssetHandle<Shader> effect) =>
        effect == AssetHandle<Shader>.None ? default : FindRows(effect.Id);

    /// <summary>
    /// Finds the rows of the shader whose id is <paramref name="shader"/>, or of <see cref="AmbianceRows"/>.
    /// </summary>
    internal GpuPointEffects FindRows(ulong shader)
    {
        ReadOnlySpan<ulong> shaders = CollectionsMarshal.AsSpan(_shaders);
        int first = shaders.IndexOf(shader);
        if (first < 0)
            return default;

        int count = 1;
        while (first + count < shaders.Length && shaders[first + count] == shader)
        {
            count++;
        }

        return new GpuPointEffects
        {
            Rows = Rows,
            First = (uint)first,
            Count = (uint)count,
        };
    }
}
