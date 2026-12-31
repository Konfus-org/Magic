using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Magic.Debugging;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Graphics.Steps;

internal sealed class RenderSteps(RenderState state, Metrics metrics, TimeProvider time)
{
    private const double RetryPauseSec = 3;

    private readonly List<RenderStep> _steps = [];

    private Range _viewSteps;

    // The steps that make the views of the frame, in the order that they run.
    private ImmutableArray<RenderStep> _viewsMakers = [];

    /// <summary>
    /// Runs <paramref name="steps"/> each frame, each after the steps that make what it takes, until the subscription
    /// ends.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// With nothing changed, when two steps make one type that neither takes, or the steps take from each other in a
    /// cycle.
    /// </exception>
    internal Subscription Register(ImmutableArray<RenderStep> steps)
    {
        if (steps.IsEmpty)
            return new Subscription(static () => { });

        Order([.. _steps, .. steps]);

        return new Subscription(() => Order([.. _steps.Where(other => !steps.Contains(other))]));
    }

    // True when a step waits to try again after a failure.
    internal bool Run(in Frame frame, RenderGraph graph, DebugView? debugView)
    {
        state.BeginFrame();
        RenderFrame once = new(frame, null, debugView, state);
        (int first, int count) = _viewSteps.GetOffsetAndLength(_steps.Count);
        for (int i = 0; i < first; i++)
        {
            Run(_steps[i], once, graph);
        }

        int views = StepInputs.ReadLast<RenderViews>(_viewsMakers)?.Count ?? 1;
        for (int view = 0; view < views; view++)
        {
            if (view > 0)
                graph.EndView();

            RenderFrame ofView = new(frame, view, debugView, state);
            for (int i = first; i < first + count; i++)
            {
                Run(_steps[i], ofView, graph);
            }
        }

        for (int i = first + count; i < _steps.Count; i++)
        {
            Run(_steps[i], once, graph);
        }

        bool hasPausedStep = false;
        foreach (RenderStep step in _steps)
        {
            hasPausedStep |= step.RetrySec is not null;
            if (step.Ticks == 0)
                continue;

            metrics.HookDurations.Record(
                (double)step.Ticks / time.TimestampFrequency,
                new KeyValuePair<string, object?>(Metrics.GemNameTag, step.Gem),
                new KeyValuePair<string, object?>(Metrics.HookTag, Metrics.GetHookName(Metrics.Hook.Render))
            );
            step.Ticks = 0;
        }

        return hasPausedStep;
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem throws, it is a failure of the frame and the gem leaves it; the others go on."
    )]
    private void Run(RenderStep step, in RenderFrame frame, RenderGraph graph)
    {
        long start = metrics.HookDurations.Start(time);
        state.BeginStep(step.LacksResource, step.LacksShader);
        if (step.Missing is null && (step.RetrySec is not { } retry || frame.AppSec >= retry))
        {
            try
            {
                step.Run(frame, graph);
                step.RetrySec = null;
            }
            catch (Exception ex)
            {
                if (step.RetrySec is null)
                    step.Failure = ($"{step.Gem} stopped rendering", $"It threw in Render: {ex}");

                step.RetrySec = frame.AppSec + RetryPauseSec;
                graph.LeaveOutOpenPass();
            }
        }

        if (step.Missing is not null || step.RetrySec is not null)
            frame.Fail(RenderFailureKind.Pass, step.Failure.What, step.Failure.Reason);

        state.EndStep();
        if (start != 0)
            step.Last.Ticks += time.GetTimestamp() - start;
    }

    // Orders each step after its makers. It throws, with nothing changed, when two make one type that neither takes,
    // or there is a cycle.
    private void Order(List<RenderStep> steps)
    {
        Dictionary<Type, ImmutableArray<RenderStep>> makers = [];
        foreach (RenderStep step in steps)
        {
            if (step.Output is not { } type)
                continue;

            ImmutableArray<RenderStep> chain = makers.GetValueOrDefault(type, []);
            bool isMadeAgain = step.Inputs.Contains(type);
            if (!isMadeAgain && chain is [RenderStep first, ..] && !first.Inputs.Contains(type))
                throw new InvalidOperationException($"Gems {first.Gem} and {step.Gem} both make {type.Name}.");

            makers[type] = isMadeAgain ? chain.Add(step) : chain.Insert(0, step);
        }

        HashSet<RenderStep> viewSteps = [.. steps.Where(static step => step.Inputs.Contains(typeof(RenderViews)))];
        while (
            steps.Find(step =>
                !viewSteps.Contains(step)
                && step.Inputs.Any(input => step.GetMakers(makers, input).Any(viewSteps.Contains))
            )
                is { } taker
        )
        {
            viewSteps.Add(taker);
        }

        steps =
        [
            .. steps.OrderBy(step =>
                step switch
                {
                    { Inputs.IsEmpty: true, Output: null } => 2,
                    _ when viewSteps.Contains(step) => 1,
                    _ => 0,
                }
            ),
        ];
        List<RenderStep> ordered = [with(steps.Count)];
        while (steps.Count > 0)
        {
            int next = steps.FindIndex(step =>
                step.Inputs.All(input => step.GetMakers(makers, input).All(ordered.Contains))
            );
            if (next < 0)
            {
                string gems = string.Join(", ", steps.Select(static step => step.Gem));

                throw new InvalidOperationException($"Gems {gems} each take what another of them makes.");
            }

            ordered.Add(steps[next]);
            steps.RemoveAt(next);
        }

        foreach (RenderStep step in ordered)
        {
            step.Bind(makers);
            step.Last = ordered.Last(other => other.Part == step.Part);
        }

        int firstViewStep = ordered.FindIndex(viewSteps.Contains);
        _viewSteps = firstViewStep < 0 ? ^0.. : firstViewStep..(firstViewStep + viewSteps.Count);
        _viewsMakers = makers.GetValueOrDefault(typeof(RenderViews), []);
        _steps.Clear();
        _steps.AddRange(ordered);
    }
}
