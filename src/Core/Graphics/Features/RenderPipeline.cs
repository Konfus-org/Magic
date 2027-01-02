using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Magic.Debugging;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Graphics.Features;

internal sealed class RenderPipeline(RenderState state, Metrics metrics, TimeProvider time)
{
    private const double RetryPauseSec = 3;

    private readonly List<RenderFeature> _features = [];

    private Range _viewFeatures;

    // The features that make the views of the frame, in the order that they run.
    private ImmutableArray<RenderFeature> _viewsMakers = [];

    // Whether a feature that threw waits to run again.
    public bool HasPausedFeature => _features.Exists(static feature => feature.RetrySec is not null);

    // Runs features each frame, each after the features that make what it takes, until the subscription
    // ends.
    // It throws, with nothing changed, when two features make one type that neither takes, or the features take from
    // each other in a cycle.
    public Subscription Register(ImmutableArray<RenderFeature> features)
    {
        if (features.IsEmpty)
            return Subscription.None;

        Order([.. _features, .. features]);

        return new Subscription(() => Order([.. _features.Where(other => !features.Contains(other))]));
    }

    public void Run(in Frame frame, RenderGraph graph, DebugView? debugView)
    {
        state.BeginFrame();
        RenderFrame once = new(frame, null, debugView, state);
        (int first, int count) = _viewFeatures.GetOffsetAndLength(_features.Count);
        for (int i = 0; i < first; i++)
        {
            Run(_features[i], once, graph);
        }

        int views = FeatureInputs.ReadLast<RenderViews>(_viewsMakers)?.Count ?? 1;
        for (int view = 0; view < views; view++)
        {
            if (view > 0)
                graph.EndView();

            RenderFrame ofView = new(frame, view, debugView, state);
            for (int i = first; i < first + count; i++)
            {
                Run(_features[i], ofView, graph);
            }
        }

        for (int i = first + count; i < _features.Count; i++)
        {
            Run(_features[i], once, graph);
        }

        foreach (RenderFeature feature in _features)
        {
            if (feature.Ticks == 0)
                continue;

            metrics.HookDurations.Record(
                (double)feature.Ticks / time.TimestampFrequency,
                new KeyValuePair<string, object?>(Metrics.GemNameTag, feature.Gem),
                new KeyValuePair<string, object?>(Metrics.HookTag, Metrics.GetHookName(Metrics.Hook.Render))
            );
            feature.Ticks = 0;
        }
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem throws, it is a failure of the frame and the gem leaves it; the others go on."
    )]
    private void Run(RenderFeature feature, in RenderFrame frame, RenderGraph graph)
    {
        long start = metrics.HookDurations.Start(time);
        state.BeginFeature(feature);
        if (feature.Missing is null && (feature.RetrySec is not { } retry || frame.AppSec >= retry))
        {
            try
            {
                feature.Run(frame, graph);
                feature.RetrySec = null;
            }
            catch (Exception ex)
            {
                if (feature.RetrySec is null)
                    feature.Failure = ($"{feature.Gem} stopped rendering", $"It threw in Render: {ex}");

                feature.RetrySec = frame.AppSec + RetryPauseSec;
                graph.LeaveOutOpenPass();
            }
        }

        if (feature.Missing is not null || feature.RetrySec is not null)
            frame.Fail(RenderFailureKind.Pass, feature.Failure.What, feature.Failure.Reason);

        state.EndFeature();
        if (start != 0)
            feature.Last.Ticks += time.GetTimestamp() - start;
    }

    // Orders each feature after its makers. It throws, with nothing changed, when two make one type that neither takes,
    // or there is a cycle.
    private void Order(List<RenderFeature> features)
    {
        Dictionary<Type, ImmutableArray<RenderFeature>> makers = [];
        foreach (RenderFeature feature in features)
        {
            if (feature.Output is not { } type)
                continue;

            ImmutableArray<RenderFeature> chain = makers.GetValueOrDefault(type, []);
            bool isMadeAgain = feature.Inputs.Contains(type);
            if (!isMadeAgain && chain is [RenderFeature first, ..] && !first.Inputs.Contains(type))
                throw new InvalidOperationException($"Gems {first.Gem} and {feature.Gem} both make {type.Name}.");

            makers[type] = isMadeAgain ? chain.Add(feature) : chain.Insert(0, feature);
        }

        HashSet<RenderFeature> viewFeatures =
        [
            .. features.Where(static feature => feature.Inputs.Contains(typeof(RenderViews))),
        ];
        while (
            features.Find(feature =>
                !viewFeatures.Contains(feature)
                && feature.Inputs.Any(input => feature.GetMakers(makers, input).Any(viewFeatures.Contains))
            )
                is { } taker
        )
        {
            viewFeatures.Add(taker);
        }

        features =
        [
            .. features.OrderBy(feature =>
                feature switch
                {
                    { Inputs.IsEmpty: true, Output: null } => 2,
                    _ when viewFeatures.Contains(feature) => 1,
                    _ => 0,
                }
            ),
        ];
        List<RenderFeature> ordered = [with(features.Count)];
        while (features.Count > 0)
        {
            int next = features.FindIndex(feature =>
                feature.Inputs.All(input => feature.GetMakers(makers, input).All(ordered.Contains))
            );
            if (next < 0)
            {
                string gems = string.Join(", ", features.Select(static feature => feature.Gem));

                throw new InvalidOperationException($"Gems {gems} each take what another of them makes.");
            }

            ordered.Add(features[next]);
            features.RemoveAt(next);
        }

        foreach (RenderFeature feature in ordered)
        {
            feature.Bind(makers);
            feature.Last = ordered.Last(other => other.Part == feature.Part);
        }

        int firstViewFeature = ordered.FindIndex(viewFeatures.Contains);
        _viewFeatures = firstViewFeature < 0 ? ^0.. : firstViewFeature..(firstViewFeature + viewFeatures.Count);
        _viewsMakers = makers.GetValueOrDefault(typeof(RenderViews), []);
        _features.Clear();
        _features.AddRange(ordered);
    }
}
