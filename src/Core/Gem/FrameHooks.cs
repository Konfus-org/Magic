using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Magic.Debugging;
using Magic.Worlds;

namespace Magic.Gem;

// Runs the frame hooks of the started gems on the game thread: each kind over the gems in the order that they were
// made. A gem that throws in a hook is logged, and runs no hook from then on.
internal sealed class FrameHooks(IReadOnlyList<StartedGem> gems, Metrics metrics, TimeProvider time, Log log)
{
    internal void Update(in Frame frame) => Run(Metrics.Hook.Update, frame);

    internal void FixedUpdate(in Frame frame) => Run(Metrics.Hook.FixedUpdate, frame);

    internal void LateUpdate(in Frame frame) => Run(Metrics.Hook.LateUpdate, frame);

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem throws, it is logged and the gem leaves the frame; the others go on."
    )]
    private void Run(Metrics.Hook hook, in Frame frame)
    {
        foreach (StartedGem gem in gems)
        {
            if (gem.HasFailed || !gem.Hooks.TryGetValue(hook, out ImmutableArray<FrameHook> hooks))
                continue;

            long start = metrics.HookDurations.Start(time);
            try
            {
                foreach (FrameHook run in hooks)
                {
                    run(in frame);
                }
            }
            catch (Exception ex)
            {
                log.Error($"Gem {gem.Name} failed in {hook} and stops running: {ex}");
                gem.HasFailed = true;
            }

            metrics.HookDurations.RecordSince(
                start,
                time,
                new KeyValuePair<string, object?>(Metrics.GemNameTag, gem.Name),
                new KeyValuePair<string, object?>(Metrics.HookTag, Metrics.GetHookName(hook))
            );
        }
    }
}
