using System.Collections.Immutable;
using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The lists of colour targets that the passes of one view draw into, kept from frame to frame, so that a frame makes
/// no new list (Code Standards, Performance).
/// </summary>
/// <remarks>
/// The GPU provider gives a transient texture one heap id for each frame in flight, so the list of a pass comes back
/// every few frames. A list that no pass asked for in <see cref="UnusedFrames"/> frames is dropped, as Core destroys a
/// named resource that no frame asked for in as many frames (<c>GpuResources.UnusedFrames</c>). Render thread.
/// </remarks>
internal sealed class TargetLists
{
    /// <summary>
    /// The frames after which a list that no pass asked for is dropped: the twin of <c>UnusedFrames</c> in Core's
    /// <c>GpuResources</c>.
    /// </summary>
    private const uint UnusedFrames = 3;

    private readonly List<(ImmutableArray<GpuTarget> Targets, uint Frame)> _lists = [];

    /// <summary>
    /// The list that holds <paramref name="targets"/>, made on the first ask, for the frame <paramref name="frame"/>
    /// of the view.
    /// </summary>
    public ImmutableArray<GpuTarget> Get(uint frame, ReadOnlySpan<GpuTarget> targets)
    {
        ImmutableArray<GpuTarget> found = default;
        for (int i = _lists.Count - 1; i >= 0; i--)
        {
            (ImmutableArray<GpuTarget> list, uint asked) = _lists[i];
            if (found.IsDefault && list.AsSpan().SequenceEqual(targets))
            {
                found = list;
                _lists[i] = (list, frame);

                continue;
            }

            // A frame count that went back, as in a new world, also drops the list.
            if (frame - asked > UnusedFrames)
                _lists.RemoveAt(i);
        }

        if (found.IsDefault)
        {
            found = [.. targets];
            _lists.Add((found, frame));
        }

        return found;
    }
}
