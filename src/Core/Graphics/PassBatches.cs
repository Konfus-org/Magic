using System.Runtime.InteropServices;

namespace Magic.Graphics;

/// <summary>
/// Puts the passes of one view into batches. The passes of a batch do not depend on each other, so the GPU provider
/// puts in the barriers of a whole batch as one, before its first pass.
/// </summary>
/// <remarks>
/// <para>
/// Each pass goes in the batch after the last pass that it depends on: the longest path to it, which gives the fewest
/// batches that the dependencies let. Passes run batch by batch, and in the order recorded inside a batch.
/// </para>
/// <para>
/// A pass depends on the passes before it that use one of its resources in another way. Passes that read a resource
/// in the same way form a read group, and run in any order: a write waits for the whole group, and a read of the group
/// waits only for what came before the group. A pass that builds an acceleration structure waits for each pass before
/// it, and each pass after it waits for it, as its build puts in barriers over all work.
/// </para>
/// <para>
/// The order follows the declared uses alone. A pass that reads or writes a resource it does not declare can run
/// before the pass that writes it. The approach is the "schedule as early as possible" of Ipotrick's "Practical,
/// efficient render graphs".
/// </para>
/// </remarks>
internal sealed class PassBatches
{
    private readonly Dictionary<GpuResource, Timeline> _timelines = [];

    private readonly List<int> _batchOfPass = [];

    private readonly List<int> _firstOfBatch = [];

    /// <summary>
    /// Adds <paramref name="passes"/>, in the order that the recording put them, to <paramref name="ordered"/> batch
    /// by batch, and the index in <paramref name="ordered"/> of each batch's first pass to
    /// <paramref name="batchStarts"/>.
    /// </summary>
    public void Order(ReadOnlySpan<GpuPass> passes, FrameList<GpuPass> ordered, FrameList<int> batchStarts)
    {
        _timelines.Clear();
        _batchOfPass.Clear();
        int batches = 0;

        // The batch of the last pass that builds an acceleration structure: each pass after it goes in a later batch.
        int fence = -1;
        foreach (GpuPass pass in passes)
        {
            ReadOnlySpan<GpuUse> uses = pass.Uses.Span;
            int batch = fence + 1;
            foreach (GpuUse use in uses)
            {
                if (_timelines.TryGetValue(new(use.Id, use.IsTexture), out Timeline timeline))
                    batch = Math.Max(batch, timeline.GetLastBatchBefore(use.Access) + 1);
            }

            if (IsFence(pass))
            {
                batch = Math.Max(batch, batches);
                fence = batch;
            }

            AddUses(uses, batch);
            _batchOfPass.Add(batch);
            batches = Math.Max(batches, batch + 1);
        }

        // A counting sort by batch, which keeps the order recorded inside each batch.
        _firstOfBatch.Clear();
        for (int i = 0; i <= batches; i++)
        {
            _firstOfBatch.Add(0);
        }

        foreach (int batch in _batchOfPass)
        {
            _firstOfBatch[batch + 1]++;
        }

        int start = ordered.Count;
        for (int i = 0; i < batches; i++)
        {
            _firstOfBatch[i + 1] += _firstOfBatch[i];
            batchStarts.Add(start + _firstOfBatch[i]);
        }

        Span<GpuPass> into = ordered.Append(passes.Length);
        for (int i = 0; i < passes.Length; i++)
        {
            int batch = _batchOfPass[i];
            into[_firstOfBatch[batch]] = passes[i];
            _firstOfBatch[batch]++;
        }
    }

    private static bool IsFence(in GpuPass pass)
    {
        if (pass.Kind != GpuPassKind.Transfer)
            return false;

        foreach (GpuCommand command in pass.Commands.Span)
        {
            if (command.Kind == GpuCommandKind.BuildAcceleration)
                return true;
        }

        return false;
    }

    private static bool IsNamedBefore(ReadOnlySpan<GpuUse> uses, GpuResource resource)
    {
        foreach (GpuUse use in uses)
        {
            if (new GpuResource(use.Id, use.IsTexture) == resource)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Adds a pass's uses, in <paramref name="batch"/>, to the timelines of their resources.
    /// </summary>
    /// <remarks>
    /// A pass that uses one resource in more than one way, such as one level read and another written, starts a group
    /// that no read joins.
    /// </remarks>
    private void AddUses(ReadOnlySpan<GpuUse> uses, int batch)
    {
        for (int i = 0; i < uses.Length; i++)
        {
            GpuResource resource = new(uses[i].Id, uses[i].IsTexture);
            if (IsNamedBefore(uses[..i], resource))
                continue;

            GpuAccess access = uses[i].Access;
            foreach (GpuUse other in uses[(i + 1)..])
            {
                if (new GpuResource(other.Id, other.IsTexture) == resource && other.Access != access)
                    access = GpuAccess.None;
            }

            ref Timeline timeline = ref CollectionsMarshal.GetValueRefOrAddDefault(
                _timelines,
                resource,
                out bool exists
            );
            timeline = exists ? timeline.Add(access, batch) : Timeline.Start(access, -1, batch);
        }
    }

    /// <summary>
    /// What one resource went through in the view so far: its last group of uses, and the batches around it.
    /// </summary>
    /// <param name="Read">
    /// The access of the last group when it is a read group, else <see cref="GpuAccess.None"/>.
    /// </param>
    /// <param name="Before">The last batch of the group before the last group, or -1.</param>
    /// <param name="Last">The last batch of the last group.</param>
    private readonly record struct Timeline(GpuAccess Read, int Before, int Last)
    {
        public static Timeline Start(GpuAccess access, int before, int batch) =>
            new(access.IsSharedRead() ? access : GpuAccess.None, before, batch);

        /// <summary>
        /// The last batch that a use as <paramref name="access"/> must come after.
        /// </summary>
        public int GetLastBatchBefore(GpuAccess access) => Read != GpuAccess.None && access == Read ? Before : Last;

        public Timeline Add(GpuAccess access, int batch) =>
            Read != GpuAccess.None && access == Read
                ? this with
                {
                    Last = Math.Max(Last, batch),
                }
                : Start(access, Last, batch);
    }
}
