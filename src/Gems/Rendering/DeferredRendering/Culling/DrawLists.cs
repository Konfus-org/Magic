using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Worlds;

namespace Magic.DeferredRendering.Culling;

/// <summary>
/// The draws that the culling kept, which the gem makes for each view.
/// </summary>
/// <remarks>
/// A list holds the indirect arguments of each batch at its first draw, and a count for each batch. List 0 holds the
/// draws that the early culling kept, list 1 those that the late culling kept, then one list for each of
/// <see cref="CasterViews"/> and one for each of <see cref="AuxiliaryViews"/>. Each argument is five 32-bit integers,
/// as <see cref="DrawPass.DrawIndexedIndirectCount"/> reads them, and draws with <see cref="Indices"/>.
/// </remarks>
public readonly record struct DrawLists
{
    public const int EarlyList = 0;

    public const int LateList = 1;

    public const int FirstCasterList = 2;

    internal const uint ArgumentBytes = 20;

    /// <summary>
    /// The bytes of one proxy draw's arguments: four 32-bit integers, as
    /// <see cref="DrawPass.DrawIndirectCount"/> reads them.
    /// </summary>
    internal const uint ProxyArgumentBytes = 16;

    public required GpuBuffer Arguments { get; init; }

    public required GpuBuffer Counts { get; init; }

    /// <summary>
    /// The slots of the lists: the index of the instance that each instance id of a draw draws, with the fade of the
    /// draw in the high bits while the instance crosses a switch of its level of detail.
    /// </summary>
    /// <remarks>
    /// A draw pass reads it as <c>DrawConstants.InstanceSlots</c>, through <c>GetInstanceIndex</c> and
    /// <c>IsFadedOut</c> of <c>Shading/Mesh.slang</c>.
    /// </remarks>
    public required GpuBuffer Slots { get; init; }

    /// <summary>
    /// The index buffer that the draws read: the world's, which holds the levels of detail after each mesh's own
    /// indices.
    /// </summary>
    public required GpuBuffer Indices { get; init; }

    /// <summary>
    /// The draws of all the batches in one list.
    /// </summary>
    public required int DrawCount { get; init; }

    public required int BatchCount { get; init; }

    /// <summary>
    /// The first list of the <see cref="AuxiliaryViews"/>, after the lists of the <see cref="CasterViews"/>.
    /// </summary>
    public required int FirstAuxiliaryList { get; init; }

    /// <summary>
    /// One draw of a proxy quad for each batch of each list, by list and then batch: six vertices for each of the
    /// batch's instances past their mesh's proxy distance.
    /// </summary>
    /// <remarks>
    /// A proxy gem's shaders draw it, with no indices.
    /// </remarks>
    public GpuBuffer ProxyArguments { get; init; }

    /// <summary>
    /// The count of proxy draws of each batch of each list: 0 or 1.
    /// </summary>
    public GpuBuffer ProxyCounts { get; init; }

    /// <summary>
    /// The proxies of the meshes, whose quads <see cref="ProxyArguments"/> draw in place of the instances far away.
    /// </summary>
    /// <remarks>
    /// A pass that draws them uses their shaders. It is null when no gem makes proxies.
    /// </remarks>
    public MeshProxies? Proxies { get; init; }

    /// <summary>
    /// The proxy draw of the <paramref name="index"/>th batch in list <paramref name="list"/>: its arguments' offset
    /// in <see cref="ProxyArguments"/> and its count's offset in <see cref="ProxyCounts"/>.
    /// </summary>
    public IndirectRange GetProxyRange(int list, int index) =>
        new(
            (((ulong)list * (ulong)BatchCount) + (ulong)index) * ProxyArgumentBytes,
            (((ulong)list * (ulong)BatchCount) + (ulong)index) * sizeof(uint),
            1
        );

    /// <summary>
    /// The range of the draws of <paramref name="batch"/>, the <paramref name="index"/>th batch, in list
    /// <paramref name="list"/>.
    /// </summary>
    internal IndirectRange GetRange(int list, int index, in DrawBatch batch) =>
        new(
            (((ulong)list * (ulong)DrawCount) + (ulong)batch.FirstDraw) * ArgumentBytes,
            (((ulong)list * (ulong)BatchCount) + (ulong)index) * sizeof(uint),
            (uint)batch.MaxDraws
        );
}
