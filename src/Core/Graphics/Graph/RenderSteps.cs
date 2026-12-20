using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Magic.Debugging;
using Magic.Graphics.Output;
using Magic.Graphics.Steps;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Graphics.Graph;

internal sealed class RenderSteps(RenderState state)
{
    private const double RetryPauseSec = 3;

    private readonly List<Step> _steps = [];

    private Range _viewSteps;

    private Func<RenderViews?> _getViews = static () => null;

    internal Subscription Register(object part)
    {
        List<Step> steps =
        [
            .. GetForms(part)
                .Select(form =>
                {
                    Type type = typeof(Step<,>).MakeGenericType(form.Input, form.Output);
                    return (Step)(
                        Activator.CreateInstance(type, part) ?? throw new InvalidOperationException(type.Name)
                    );
                }),
        ];
        if (steps.Count == 0)
            return new Subscription(static () => { });

        Order([.. _steps, .. steps]);

        return new Subscription(() => Order([.. _steps.Where(other => other.Part != part)]));
    }

    internal bool HasMissingInput(object part) => _steps.Exists(step => step.Part == part && step.Missing is not null);

    internal void Run(in Frame frame, RenderGraph graph, DebugView? debugView)
    {
        state.BeginFrame();
        RenderFrame once = new(frame, null, debugView, state);
        (int first, int count) = _viewSteps.GetOffsetAndLength(_steps.Count);
        for (int i = 0; i < first; i++)
        {
            Run(_steps[i], once, graph);
        }

        int views = _getViews()?.Count ?? 1;
        Frame viewsFrame = frame;
        graph.View(
            views,
            view =>
            {
                RenderFrame ofView = new(viewsFrame, view, debugView, state);
                for (int i = first; i < first + count; i++)
                {
                    Run(_steps[i], ofView, graph);
                }
            }
        );

        for (int i = first + count; i < _steps.Count; i++)
        {
            Run(_steps[i], once, graph);
        }

        bool hasPausedStep = false;
        foreach (Step step in _steps)
        {
            hasPausedStep |= step.RetrySec is not null;
            if (step.Ticks == 0)
                continue;

            Metrics.HookDurations.Record(
                (double)step.Ticks / Stopwatch.Frequency,
                new KeyValuePair<string, object?>(Metrics.GemNameTag, step.Gem),
                new KeyValuePair<string, object?>(Metrics.HookTag, Metrics.HookName(Metrics.Hook.Render))
            );
            step.Ticks = 0;
        }
        state.HasPausedStep = hasPausedStep;
    }

    // What each render form of the part takes and makes, with None for a side that it lacks.
    private static IEnumerable<(Type Input, Type Output)> GetForms(object part)
    {
        if (part is IRender)
            yield return (typeof(None), typeof(None));

        foreach (Type contract in part.GetType().GetInterfaces())
        {
            if (!contract.IsGenericType)
                continue;

            Type form = contract.GetGenericTypeDefinition();
            Type[] types = contract.GenericTypeArguments;
            if (form == typeof(IRender<,>))
                yield return (types[0], types[1]);

            if (form == typeof(IRenderFrom<>))
                yield return (types[0], typeof(None));

            if (form == typeof(IRenderInto<>))
                yield return (typeof(None), types[0]);
        }
    }

    private static (Expression HasValue, Expression Value) ReadMade(Maker maker)
    {
        Expression made = Expression.Property(Expression.Constant(maker.Step), nameof(Step<,>.Made));

        return (
            Expression.Property(made, nameof(Nullable<>.HasValue)),
            Expression.Property(made, nameof(Nullable<>.Value))
        );
    }

    private static (Expression HasValue, Expression Value) ReadMade(ImmutableArray<Maker> makers)
    {
        (Expression hasValue, Expression value) = ReadMade(makers[0]);
        foreach (Maker maker in makers.Skip(1))
        {
            (Expression hasNewer, Expression newer) = ReadMade(maker);
            value = Expression.Condition(hasNewer, newer, value);
            hasValue = Expression.OrElse(hasNewer, hasValue);
        }

        return (hasValue, value);
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem throws, it is a failure of the frame and the gem leaves it; the others go on."
    )]
    private void Run(Step step, in RenderFrame frame, RenderGraph graph)
    {
        long start = Metrics.HookDurations.Start();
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
            frame.Fail(RenderFailure.Pass, step.Failure.What, step.Failure.Reason);

        state.EndStep();
        if (start != 0)
            step.Last.Ticks += Stopwatch.GetTimestamp() - start;
    }

    // Orders each step after its makers. It throws, with nothing changed, when two make one type that neither takes,
    // or there is a cycle.
    private void Order(List<Step> steps)
    {
        HashSet<Type> madeTypes = [.. steps.SelectMany(static step => step.Outputs).Select(static maker => maker.Type)];
        foreach (Step step in steps)
        {
            step.FindInputs(madeTypes);
        }

        Dictionary<Type, ImmutableArray<Maker>> makers = [];
        foreach (Step step in steps)
        {
            foreach (Maker maker in step.Outputs)
            {
                ImmutableArray<Maker> chain = makers.GetValueOrDefault(maker.Type, []);
                bool isMadeAgain = step.Inputs.Contains(maker.Type);
                if (!isMadeAgain && chain is [{ Step: Step first }, ..] && !first.Inputs.Contains(maker.Type))
                    throw new InvalidOperationException(
                        $"Gems {first.Gem} and {step.Gem} both make {maker.Type.Name}."
                    );

                makers[maker.Type] = isMadeAgain ? chain.Add(maker) : chain.Insert(0, maker);
            }
        }

        HashSet<Step> viewSteps = [.. steps.Where(static step => step.Inputs.Contains(typeof(RenderViews)))];
        Func<RenderViews?> getViews = static () => null;
        if (makers.TryGetValue(typeof(RenderViews), out ImmutableArray<Maker> views))
        {
            (Expression hasViews, Expression made) = ReadMade(views);
            getViews = Expression
                .Lambda<Func<RenderViews?>>(
                    Expression.Condition(
                        hasViews,
                        Expression.Convert(made, typeof(RenderViews?)),
                        Expression.Default(typeof(RenderViews?))
                    )
                )
                .Compile();
        }

        while (
            steps.Find(step =>
                !viewSteps.Contains(step)
                && step.Inputs.Any(input => step.GetMakers(makers, input).Any(maker => viewSteps.Contains(maker.Step)))
            )
                is { } taker
        )
        {
            viewSteps.Add(taker);
        }

        steps =
        [
            .. steps.OrderBy(step =>
                step.Inputs.IsEmpty && step.Outputs.IsEmpty ? 2
                : viewSteps.Contains(step) ? 1
                : 0
            ),
        ];
        List<Step> ordered = [with(steps.Count)];
        while (steps.Count > 0)
        {
            int next = steps.FindIndex(step =>
                step.Inputs.All(input => step.GetMakers(makers, input).All(maker => ordered.Contains(maker.Step)))
            );
            if (next < 0)
            {
                string gems = string.Join(", ", steps.Select(static step => step.Gem));
                throw new InvalidOperationException($"Gems {gems} each take what another of them makes.");
            }

            ordered.Add(steps[next]);
            steps.RemoveAt(next);
        }

        foreach (Step step in ordered)
        {
            step.Bind(makers);
            step.Last = ordered.Last(other => other.Part == step.Part);
        }

        int firstViewStep = ordered.FindIndex(viewSteps.Contains);
        _viewSteps = firstViewStep < 0 ? ^0.. : firstViewStep..(firstViewStep + viewSteps.Count);
        _getViews = getViews;
        _steps.Clear();
        _steps.AddRange(ordered);
    }

    private readonly record struct None;

    private readonly record struct Maker(Type Type, Step Step);

    private abstract class Step(object part)
    {
        public object Part { get; } = part;

        public string Gem { get; } = GemRegistry.GetGemName(part.GetType());

        public string LacksResource { get; } = $"{GemRegistry.GetGemName(part.GetType())} lacks a resource";

        public string LacksShader { get; } = $"{GemRegistry.GetGemName(part.GetType())} lacks a shader";

        public abstract ImmutableArray<Maker> Outputs { get; }

        public abstract ImmutableArray<Type> Inputs { get; }

        public Type? Missing { get; protected set; }

        public double? RetrySec { get; set; }

        public (string What, string Reason) Failure { get; set; }

        public Step Last
        {
            get => field ?? this;
            set;
        }

        public long Ticks { get; set; }

        public abstract void Run(in RenderFrame frame, RenderGraph graph);

        public abstract void Bind(IReadOnlyDictionary<Type, ImmutableArray<Maker>> makers);

        public abstract void FindInputs(IReadOnlySet<Type> made);

        public ImmutableArray<Maker> GetMakers(IReadOnlyDictionary<Type, ImmutableArray<Maker>> makers, Type type)
        {
            if (!makers.TryGetValue(type, out ImmutableArray<Maker> chain))
                return [];

            for (int i = 0; i < chain.Length; i++)
            {
                if (chain[i].Step == this)
                    return chain[..i];
            }

            return chain;
        }
    }

    private sealed class Step<TInput, TOutput> : Step
        where TInput : struct
        where TOutput : struct
    {
        private static readonly ConstructorInfo? _constructor = typeof(TInput)
            .GetConstructors()
            .MaxBy(static constructor => constructor.GetParameters().Length);

        private static readonly ImmutableArray<Type> _members =
        [
            .. _constructor
                ?.GetParameters()
                .Select(static parameter =>
                    Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType
                )
                ?? [],
        ];

        private readonly Renders _render;

        private bool _isWhole;

        private ImmutableArray<Type> _inputs = _members;

        private Func<TInput?> _take = static () => default(TInput);

        public Step(object part)
            : base(part)
        {
            _render = part switch
            {
                IRender<TInput, TOutput> both => both.Render,
                IRenderFrom<TInput> from => (in RenderFrame frame, RenderGraph graph, in TInput input) =>
                {
                    from.Render(frame, graph, input);

                    return null;
                },
                IRenderInto<TOutput> into => (in RenderFrame frame, RenderGraph graph, in TInput _) =>
                    into.Render(frame, graph),
                IRender plain => (in RenderFrame frame, RenderGraph graph, in TInput _) =>
                {
                    plain.Render(frame, graph);

                    return null;
                },
                _ => throw new UnreachableException(),
            };
            Outputs = typeof(TOutput) == typeof(None) ? [] : [new Maker(typeof(TOutput), this)];
        }

        public TOutput? Made { get; private set; }

        public override ImmutableArray<Maker> Outputs { get; }

        public override ImmutableArray<Type> Inputs => _inputs;

        public override void FindInputs(IReadOnlySet<Type> made)
        {
            _isWhole = made.Contains(typeof(TInput));
            _inputs = _isWhole ? [typeof(TInput)] : _members;
        }

        public override void Run(in RenderFrame frame, RenderGraph graph)
        {
            Made = null;
            if (_take() is { } input)
                Made = _render(frame, graph, input);
        }

        public override void Bind(IReadOnlyDictionary<Type, ImmutableArray<Maker>> makers)
        {
            Made = null;
            Missing = null;
            if (_isWhole)
            {
                ImmutableArray<Maker> taken = GetMakers(makers, typeof(TInput));
                if (taken.IsEmpty)
                {
                    Missing = typeof(TInput);
                    Failure = ($"{Gem} lacks an input", $"It takes {typeof(TInput).Name}, which only it makes.");

                    return;
                }

                (Expression hasValue, Expression value) = ReadMade(taken);
                _take = Expression
                    .Lambda<Func<TInput?>>(
                        Expression.Condition(
                            hasValue,
                            Expression.Convert(value, typeof(TInput?)),
                            Expression.Default(typeof(TInput?))
                        )
                    )
                    .Compile();

                return;
            }

            if (_constructor is null)
                return;

            List<Expression> arguments = [];
            List<Expression> made = [];
            foreach (ParameterInfo parameter in _constructor.GetParameters())
            {
                Type type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
                ImmutableArray<Maker> taken = GetMakers(makers, type);
                if (taken.IsEmpty)
                {
                    if (Missing is null && parameter.ParameterType == type)
                    {
                        Missing = type;
                        Failure = ($"{Gem} lacks an input", $"It takes {type.Name}, which no listed gem makes.");
                    }

                    arguments.Add(Expression.Default(parameter.ParameterType));
                    continue;
                }

                (Expression hasValue, Expression value) = ReadMade(taken);
                if (parameter.ParameterType == type)
                {
                    made.Add(hasValue);
                    arguments.Add(value);
                    continue;
                }

                arguments.Add(
                    Expression.Condition(
                        hasValue,
                        Expression.Convert(value, parameter.ParameterType),
                        Expression.Default(parameter.ParameterType)
                    )
                );
            }

            Expression input = Expression.Convert(Expression.New(_constructor, arguments), typeof(TInput?));
            Expression body =
                made.Count == 0
                    ? input
                    : Expression.Condition(
                        made.Aggregate(Expression.AndAlso),
                        input,
                        Expression.Default(typeof(TInput?))
                    );
            _take = Expression.Lambda<Func<TInput?>>(body).Compile();
        }

        private delegate TOutput? Renders(in RenderFrame frame, RenderGraph graph, in TInput input);
    }
}
