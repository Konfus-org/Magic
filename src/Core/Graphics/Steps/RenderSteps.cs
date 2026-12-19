using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Graphics.Steps;

/// <summary>
/// The gems that render, each render form after each form whose output it takes.
/// </summary>
/// <remarks>
/// Register each gem's parts as the gem is made, then pump them once a frame on the render thread. Logs and timings
/// name a gem by its assembly, as the project lists it.
/// </remarks>
internal sealed class RenderSteps(DebugViews debugViews)
{
    private const string Hook = "Render";

    private const double RetryPauseSec = 3;

    private readonly List<Step> _steps = [];

    // The steps that run once for each view, after the steps that run once before the views.
    private Range _viewSteps;

    // Reads the views from the step that makes RenderViews. Null when no step made them.
    private Func<RenderViews?> _getViews = static () => null;

    private List<(RenderFailure Kind, string What)> _failures = [];

    private List<(RenderFailure Kind, string What)> _failedBefore = [];

    // The step that runs now; null between the steps.
    private Step? _running;

    /// <summary>
    /// What failed in this frame, each one time, in the order first told to <see cref="Fail"/>.
    /// </summary>
    public ReadOnlySpan<(RenderFailure Kind, string What)> Failures => CollectionsMarshal.AsSpan(_failures);

    /// <summary>
    /// Whether a step that threw is out of the frame that <see cref="Pump"/> recorded last.
    /// </summary>
    /// <remarks>
    /// That step, and each step that must take what it makes, asked for none of the resources that they keep.
    /// </remarks>
    public bool HasPausedStep { get; private set; }

    /// <summary>
    /// Whether an ask or an upload of the step that runs now failed. See <see cref="RenderFrame.LacksResource"/>.
    /// </summary>
    public bool LacksResource { get; private set; }

    /// <summary>
    /// Adds a step of the frame for each render form that <paramref name="part"/> implements, until the subscription
    /// ends.
    /// </summary>
    /// <remarks>
    /// A part with no render form adds nothing. It throws, and names the gems and the type, when the part makes what
    /// another gem makes, or when the inputs make a cycle. Then the gems registered before stay as they were.
    /// </remarks>
    /// <param name="part">The part of a gem, or a step of Core.</param>
    public Subscription Register(object part)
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

    /// <summary>
    /// Whether <paramref name="part"/> must take what no registered gem makes. It does not render until such a gem
    /// registers.
    /// </summary>
    public bool HasMissingInput(object part) => _steps.Exists(step => step.Part == part && step.Missing is not null);

    /// <summary>
    /// Tells that <paramref name="what"/> failed in this frame. See <see cref="RenderFrame.Fail"/>.
    /// </summary>
    public void Fail(RenderFailure kind, string what, string reason)
    {
        (RenderFailure, string) failure = (kind, what);
        if (_failures.Contains(failure))
            return;

        _failures.Add(failure);
        if (!_failedBefore.Contains(failure))
            Log.Error($"{kind} failed: {what}. {reason}");
    }

    /// <summary>
    /// Tells that the step that runs now lacks a resource, because an ask of it failed with
    /// <paramref name="reason"/>.
    /// </summary>
    public void FailAsk(string reason)
    {
        LacksResource = true;
        Fail(RenderFailure.Resource, _running?.LacksResource ?? "The frame lacks a resource", reason);
    }

    /// <summary>
    /// Tells that the step that runs now lacks a shader, because one that it runs was not built.
    /// </summary>
    public void FailShader() =>
        Fail(
            RenderFailure.Shader,
            _running?.LacksShader ?? "The frame lacks a shader",
            "a shader that the step runs was not built."
        );

    /// <summary>
    /// Tells that an upload of the step that runs now was dropped, because the upload ring has no room. The step lacks
    /// a resource then, unless the upload fails alone (<paramref name="isAlone"/>): its owner sends it in a later frame.
    /// </summary>
    public void FailUpload(bool isAlone)
    {
        LacksResource |= !isAlone;
        Fail(RenderFailure.Resource, "Uploads are dropped", "the GPU provider has no room to stage them.");
    }

    /// <summary>
    /// Records each gem's steps of the frame in order into <paramref name="graph"/>, and times each gem one time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The steps before the views run once. Then the steps of a view run once for each view that the frame draws, and
    /// a view's passes come after every pass of the view before. The steps that take and make nothing run last.
    /// </para>
    /// <para>
    /// A step that takes what no gem makes, or that threw less than <see cref="RetryPauseSec"/> ago, is skipped as a
    /// <see cref="RenderFailure.Pass"/> failure. What it makes stays unmade: a step that must take it is skipped too,
    /// and a step that can take it runs without it.
    /// </para>
    /// </remarks>
    public void Pump(in Frame frame, RenderGraph graph)
    {
        // The last frame's failures are kept, to find which of this frame's are new.
        (_failedBefore, _failures) = (_failures, _failedBefore);
        _failures.Clear();

        // The debug view is read once, so each step of the frame draws the same one.
        DebugView? debugView = debugViews.ShownView;
        RenderFrame once = new(frame, null, debugView, this);
        (int first, int count) = _viewSteps.GetOffsetAndLength(_steps.Count);
        for (int i = 0; i < first; i++)
        {
            Run(_steps[i], once, graph);
        }

        // One view unless the step that makes the views, which ran before them, tells of more.
        int views = _getViews()?.Count ?? 1;
        for (int view = 0; view < views; view++)
        {
            if (view > 0)
                graph.OrderPasses();

            RenderFrame ofView = new(frame, view, debugView, this);
            for (int i = first; i < first + count; i++)
            {
                Run(_steps[i], ofView, graph);
            }
        }

        for (int i = first + count; i < _steps.Count; i++)
        {
            Run(_steps[i], once, graph);
        }

        // Each gem is timed one time a frame, for the time of all its steps in each view.
        HasPausedStep = false;
        foreach (Step step in _steps)
        {
            HasPausedStep |= step.RetrySec is not null;
            if (step.Ticks == 0)
                continue;

            Metrics.HookDurations.Record(
                (double)step.Ticks / Stopwatch.Frequency,
                new KeyValuePair<string, object?>(Metrics.GemNameTag, step.Gem),
                new KeyValuePair<string, object?>(Metrics.HookTag, Hook)
            );
            step.Ticks = 0;
        }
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

    // Reads what the maker's step made at its last run: whether it made anything, and the value.
    private static (Expression HasValue, Expression Value) ReadMade(Maker maker)
    {
        Expression made = Expression.Property(Expression.Constant(maker.Step), nameof(Step<,>.Made));

        return (
            Expression.Property(made, nameof(Nullable<>.HasValue)),
            Expression.Property(made, nameof(Nullable<>.Value))
        );
    }

    // Reads the newest value of a type: whether one of its makers made it at its last run, and the value of the last
    // maker that did.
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

    // Its time goes to the gem's last step, which holds the time of all the gem's steps in the frame.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a gem throws, it is a failure of the frame and the gem leaves it; the others go on."
    )]
    private void Run(Step step, in RenderFrame frame, RenderGraph graph)
    {
        long start = Metrics.HookDurations.Start();
        _running = step;
        LacksResource = false;
        if (step.Missing is null && (step.RetrySec is not { } retry || frame.AppSec >= retry))
        {
            try
            {
                step.Run(frame, graph);
                step.RetrySec = null;
            }
            catch (Exception ex)
            {
                // A step that throws again at a retry keeps the first throw's texts: only a new failure is logged.
                if (step.RetrySec is null)
                    step.Failure = ($"{step.Gem} stopped rendering", $"It threw in Render: {ex}");

                step.RetrySec = frame.AppSec + RetryPauseSec;
                graph.LeaveOutOpenPass();
            }
        }

        // Tell the failure in each frame that the step is out. Fail logs it only when it is new.
        if (step.Missing is not null || step.RetrySec is not null)
            frame.Fail(RenderFailure.Pass, step.Failure.What, step.Failure.Reason);

        _running = null;
        if (start != 0)
            step.Last.Ticks += Stopwatch.GetTimestamp() - start;
    }

    // Orders each step after its makers. It throws, with nothing changed, when two make one type that neither takes,
    // or there is a cycle.
    private void Order(List<Step> steps)
    {
        // A step takes its input type whole when a step makes that type, else one input for each member of it.
        HashSet<Type> madeTypes = [.. steps.SelectMany(static step => step.Outputs).Select(static maker => maker.Type)];
        foreach (Step step in steps)
        {
            step.FindInputs(madeTypes);
        }

        // The makers of each type: the one that does not take the type, then each that takes it and makes it again,
        // in the order of the gems.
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

        // Each step that takes the views, and each that takes what such a step makes, runs once for each view.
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

        // The first waiting gem whose makers are all placed goes next, so gems keep their order where it is free.
        // The steps of a view wait for those before the views, and a gem that takes and makes nothing waits at the
        // end; the sort keeps the order of equals.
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

    /// <summary>
    /// What a render form lacks: the input of one that takes nothing, the output of one that makes nothing.
    /// </summary>
    private readonly record struct None;

    /// <summary>
    /// A type a step makes, and the step.
    /// </summary>
    private readonly record struct Maker(Type Type, Step Step);

    /// <summary>
    /// A gem's render form: what it takes, what it makes, and what it made at its last run for the gems after it.
    /// </summary>
    private abstract class Step(object part)
    {
        public object Part { get; } = part;

        public string Gem { get; } = GemRegistry.GetGemName(part.GetType());

        /// <summary>
        /// What a frame lacks when an ask of the step failed, made one time, so a frame allocates no text.
        /// </summary>
        public string LacksResource { get; } = $"{GemRegistry.GetGemName(part.GetType())} lacks a resource";

        /// <summary>
        /// What a frame lacks when a shader of the step failed, made one time, so a frame allocates no text.
        /// </summary>
        public string LacksShader { get; } = $"{GemRegistry.GetGemName(part.GetType())} lacks a shader";

        /// <summary>
        /// The type it makes, or none.
        /// </summary>
        public abstract ImmutableArray<Maker> Outputs { get; }

        /// <summary>
        /// Each type it takes, as <see cref="FindInputs"/> found them.
        /// </summary>
        public abstract ImmutableArray<Type> Inputs { get; }

        /// <summary>
        /// A type it must take that no gem makes, after it is bound. It does not render until such a gem registers.
        /// </summary>
        public Type? Missing { get; protected set; }

        /// <summary>
        /// The <see cref="Frame.AppSec"/> from which a step that threw is tried again; null while it renders.
        /// </summary>
        public double? RetrySec { get; set; }

        /// <summary>
        /// Why it does not render, made one time when its input is missing or it throws, so a frame allocates no text.
        /// </summary>
        public (string What, string Reason) Failure { get; set; }

        /// <summary>
        /// The gem's last step in the order, which holds the time of all the gem's steps. The step itself until it is
        /// ordered.
        /// </summary>
        public Step Last
        {
            get => field ?? this;
            set;
        }

        /// <summary>
        /// The <see cref="Stopwatch"/> ticks that the gem's steps took this frame, on the gem's last step.
        /// </summary>
        public long Ticks { get; set; }

        /// <summary>
        /// Records the gem's passes when each input it must take was made this frame, and keeps what it made.
        /// </summary>
        public abstract void Run(in RenderFrame frame, RenderGraph graph);

        /// <summary>
        /// Builds, one time, how each frame takes its input from the outputs of <paramref name="makers"/>.
        /// </summary>
        public abstract void Bind(IReadOnlyDictionary<Type, ImmutableArray<Maker>> makers);

        /// <summary>
        /// Finds <see cref="Inputs"/>: the input type itself when it is one of <paramref name="made"/>, the types
        /// that the steps make, else the type of each member of the input record.
        /// </summary>
        public abstract void FindInputs(IReadOnlySet<Type> made);

        /// <summary>
        /// The makers that the step takes <paramref name="type"/> from: all of them, or those before the step when it
        /// makes the type again. A taker gets the value of the last of them that made one.
        /// </summary>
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

    /// <summary>
    /// A step whose input is built each frame from its makers' typed outputs.
    /// </summary>
    /// <remarks>
    /// A compiled constructor call builds the input, so a frame does not box or reflect. Each render form is called as
    /// <see cref="IRender{TInput, TOutput}"/>, with <see cref="None"/> for what it lacks.
    /// </remarks>
    private sealed class Step<TInput, TOutput> : Step
        where TInput : struct
        where TOutput : struct
    {
        // The input record's constructor with the most parameters, one for each input. Null for None.
        private static readonly ConstructorInfo? _constructor = typeof(TInput)
            .GetConstructors()
            .MaxBy(static constructor => constructor.GetParameters().Length);

        // The type of each input of the record, without its nullable.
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

        // Whether the step takes TInput as one made value, and not as a record of made values.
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

        /// <summary>
        /// What it made at its last run; null when it made nothing, wasn't run or threw.
        /// </summary>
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

        /// <summary>
        /// Builds <c>input = madeA.HasValue &amp;&amp; ... ? new TInput(madeA.Value, madeB, ...) : null</c>.
        /// </summary>
        /// <remarks>
        /// A nullable input with no maker is passed as null. An input with more than one maker is the value of the
        /// last maker that made one. A step that takes its input type whole gets
        /// <c>input = made.HasValue ? made.Value : null</c>.
        /// </remarks>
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

                // A nullable input is the made value, or null while its maker made nothing.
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
