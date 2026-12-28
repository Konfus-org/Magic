using Magic.Graphics.Api;
using Magic.VulkanGraphics.Device;
using Magic.VulkanGraphics.Frames;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Heap;

/// <summary>
/// The placement of the transient textures in the block of memory that they share: how long each one lives in a frame,
/// and where it goes. It makes no Vulkan call.
/// </summary>
/// <remarks>
/// <para>
/// The placement is the one of Ipotrick, "Practical, efficient render graphs", 2026
/// (https://ipotrick.github.io/site/blogs/practical-efficient-rendergraphs/): the longest lifetimes first, each at
/// the lowest offset where no texture whose lifetime overlaps it is. Two textures whose lifetimes do not overlap share
/// memory.
/// </para>
/// <para>
/// A texture is placed by its held lifetime: the union of its lifetimes in each frame since it was made. The passes of
/// a frame change from one frame to the next, as views update in turns, and a placement by each frame's own lifetimes
/// moved the textures each frame, which made their images again. So each texture that lives is placed, also when the
/// frame does not ask for it, and a held lifetime only grows: the placement settles, and changes only when a texture is
/// made or destroyed, or a held lifetime grows.
/// </para>
/// </remarks>
internal static class TransientPlacement
{
    /// <summary>
    /// Sets the last batch that uses each texture of <paramref name="asked"/>, with the stages and access of that batch,
    /// and grows its held lifetime to hold each batch that uses it.
    /// </summary>
    /// <remarks>
    /// A texture that no pass uses lives in the first batch alone.
    /// </remarks>
    /// <returns>True when a held lifetime grew.</returns>
    public static bool FindLifetimes(
        in GpuCommands commands,
        ReadOnlySpan<Recording> recordings,
        List<Transient> asked,
        Dictionary<uint, Transient> byId
    )
    {
        bool isGrown = false;
        foreach (Transient transient in asked)
        {
            transient.Last = -1;
            transient.LastUse = (VkPipelineStageFlags2.None, VkAccessFlags2.None);
        }

        for (int batch = 0; batch < commands.BatchStarts.Length; batch++)
        {
            int first = commands.BatchStarts.Span[batch];
            ReadOnlySpan<GpuPass> passes = commands.GetBatch(batch);
            for (int i = 0; i < passes.Length; i++)
            {
                // A pass that records only its clears uses only its targets.
                bool isClearOnly = recordings[first + i] == Recording.ClearsOnly;
                if (!isClearOnly && recordings[first + i] != Recording.Recorded)
                    continue;

                isGrown |= GrowLifetimes(passes[i], batch, isClearOnly, byId);
            }
        }

        foreach (Transient transient in asked)
        {
            if (transient.Last < 0)
                isGrown |= GrowHeld(transient, 0);
        }

        return isGrown;
    }

    /// <summary>
    /// Sorts <paramref name="placed"/>, and gives each texture its offset in the block by its held lifetime.
    /// </summary>
    /// <returns>
    /// The bytes that the placement needs, and the memory types that suit all of the textures.
    /// </returns>
    public static (ulong Bytes, uint Types) Place(List<Transient> placed)
    {
        // The longest lifetime first, then the biggest: the sand fills the glass around the stones. The number of each
        // transient breaks a tie, so equal transients keep their order.
        placed.Sort(ComparePlacement);
        ulong bytes = 0;
        uint types = uint.MaxValue;
        for (int i = 0; i < placed.Count; i++)
        {
            Transient transient = placed[i];
            transient.Offset = FindOffset(placed, i);
            bytes = Math.Max(bytes, transient.Offset + transient.Requirements.size);
            types &= transient.Requirements.memoryTypeBits;
        }

        return (bytes, types);
    }

    /// <summary>
    /// Gets what the first use of <paramref name="transient"/> waits for: the last uses of each texture of
    /// <paramref name="asked"/> that ends before it begins, in memory that it shares.
    /// </summary>
    public static (VkPipelineStageFlags2 Stages, VkAccessFlags2 Access) FindAliasWait(
        Transient transient,
        List<Transient> asked
    )
    {
        ulong start = transient.Offset;
        ulong end = start + transient.Requirements.size;
        (VkPipelineStageFlags2 Stages, VkAccessFlags2 Access) wait = (
            VkPipelineStageFlags2.TopOfPipe,
            VkAccessFlags2.None
        );
        foreach (Transient other in asked)
        {
            ulong otherEnd = other.Offset + other.Requirements.size;
            bool isShared = other.Offset < end && start < otherEnd;
            if (isShared && other.HeldLast < transient.HeldFirst)
                wait = (wait.Stages | other.LastUse.Stages, wait.Access | other.LastUse.Access);
        }

        return wait;
    }

    public static ulong AlignUp(ulong value, ulong alignment) => (value + alignment - 1) / alignment * alignment;

    // Adds the uses of a pass of batch to the last use of each texture that it uses, and grows the held lifetime of each
    // to hold the batch. A pass that is only cleared uses only its targets. True when a held lifetime grew.
    private static bool GrowLifetimes(in GpuPass pass, int batch, bool isClearOnly, Dictionary<uint, Transient> byId)
    {
        bool isGrown = false;
        foreach (GpuUse use in pass.Uses.Span)
        {
            if (isClearOnly && use.Access is not (GpuAccess.ColorTarget or GpuAccess.DepthTarget))
                continue;

            if (!use.IsTexture || !byId.TryGetValue(use.Id, out Transient? transient))
                continue;

            (VkPipelineStageFlags2 stages, VkAccessFlags2 access) = use.Access.ToStageAndAccess();
            if (batch > transient.Last)
                transient.LastUse = (VkPipelineStageFlags2.None, VkAccessFlags2.None);

            transient.LastUse = (transient.LastUse.Stages | stages, transient.LastUse.Access | access);
            transient.Last = batch;
            isGrown |= GrowHeld(transient, batch);
        }

        return isGrown;
    }

    // Grows the held lifetime of transient to hold batch. False when it held the batch already.
    private static bool GrowHeld(Transient transient, int batch)
    {
        if (batch >= transient.HeldFirst && batch <= transient.HeldLast)
            return false;

        transient.HeldFirst = Math.Min(transient.HeldFirst, batch);
        transient.HeldLast = Math.Max(transient.HeldLast, batch);

        return true;
    }

    // The lowest offset, at the texture's alignment, where texture index of the placement overlaps
    // no texture placed before it whose lifetime overlaps its own.
    private static ulong FindOffset(List<Transient> placed, int index)
    {
        Transient transient = placed[index];
        ulong alignment = Math.Max(1, transient.Requirements.alignment);
        ulong size = transient.Requirements.size;

        // Each candidate is the start of the block or the end of a placed texture; the lowest that fits wins.
        ulong best = ulong.MaxValue;
        for (int candidate = -1; candidate < index; candidate++)
        {
            ulong offset =
                candidate < 0 ? 0 : AlignUp(placed[candidate].Offset + placed[candidate].Requirements.size, alignment);
            if (offset < best && Fits(placed, index, offset, size))
                best = offset;
        }

        return best;
    }

    private static bool Fits(List<Transient> placed, int index, ulong offset, ulong size)
    {
        for (int i = 0; i < index; i++)
        {
            ulong start = placed[i].Offset;
            ulong end = start + placed[i].Requirements.size;
            if (IsOverlapping(placed[i], placed[index]) && offset < end && start < offset + size)
                return false;
        }

        return true;
    }

    private static bool IsOverlapping(Transient left, Transient right) =>
        left.HeldFirst <= right.HeldLast && right.HeldFirst <= left.HeldLast;

    private static int ComparePlacement(Transient left, Transient right)
    {
        if (left.HeldLast - left.HeldFirst != right.HeldLast - right.HeldFirst)
            return (right.HeldLast - right.HeldFirst).CompareTo(left.HeldLast - left.HeldFirst);

        if (left.Requirements.size != right.Requirements.size)
            return right.Requirements.size.CompareTo(left.Requirements.size);

        return left.Number.CompareTo(right.Number);
    }
}
