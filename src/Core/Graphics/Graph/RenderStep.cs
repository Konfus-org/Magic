using System.Collections.Immutable;
using System.Linq;
using Magic.Graphics.Steps;

namespace Magic.Graphics.Graph;

/// <summary>
/// A step that makes a <typeparamref name="T"/> for the steps after it.
/// </summary>
internal interface IMakes<T>
    where T : struct
{
    /// <summary>
    /// What it made this frame, or null.
    /// </summary>
    T? Made { get; }
}

/// <summary>
/// One render form of a part of a gem, as the gem's registration gives it: what it takes, what it makes, and how it
/// runs.
/// </summary>
internal abstract class RenderStep(object part, string gem, StepInputs inputs)
{
    public object Part { get; } = part;

    public string Gem { get; } = gem;

    public string LacksResource { get; } = $"{gem} lacks a resource";

    public string LacksShader { get; } = $"{gem} lacks a shader";

    /// <summary>
    /// The type that it makes, or null for none.
    /// </summary>
    public abstract Type? Output { get; }

    /// <summary>
    /// The types that it takes from the steps before it.
    /// </summary>
    public ImmutableArray<Type> Inputs { get; } = [.. inputs.Asked.Select(static input => input.Type)];

    public Type? Missing { get; private set; }

    public double? RetrySec { get; set; }

    public (string What, string Reason) Failure { get; set; }

    public RenderStep Last
    {
        get => field ?? this;
        set;
    }

    public long Ticks { get; set; }

    protected StepInputs StepInputs { get; } = inputs;

    // The plain form of IRender, which takes and makes nothing.
    public static RenderStep Of(IRender part, string gem) =>
        new RenderStep<None, None>(
            part,
            gem,
            (in RenderFrame frame, RenderGraph graph, in None _) =>
            {
                part.Render(frame, graph);

                return null;
            },
            static _ => default
        );

    public static RenderStep From<TInput>(IRenderFrom<TInput> part, string gem, Func<StepInputs, TInput>? take = null)
        where TInput : struct =>
        new RenderStep<TInput, None>(
            part,
            gem,
            (in RenderFrame frame, RenderGraph graph, in TInput input) =>
            {
                part.Render(frame, graph, input);

                return null;
            },
            take ?? (static inputs => inputs.Get<TInput>())
        );

    public static RenderStep Into<TOutput>(IRenderInto<TOutput> part, string gem)
        where TOutput : struct =>
        new RenderStep<None, TOutput>(
            part,
            gem,
            (in RenderFrame frame, RenderGraph graph, in None _) => part.Render(frame, graph),
            static _ => default
        );

    public static RenderStep Of<TInput, TOutput>(
        IRender<TInput, TOutput> part,
        string gem,
        Func<StepInputs, TInput>? take
    )
        where TInput : struct
        where TOutput : struct =>
        new RenderStep<TInput, TOutput>(part, gem, part.Render, take ?? (static inputs => inputs.Get<TInput>()));

    // A step that takes and makes nothing.
    public static RenderStep Of(object part, string gem, Renders render) =>
        new RenderStep<None, None>(
            part,
            gem,
            (in RenderFrame frame, RenderGraph graph, in None _) =>
            {
                render(frame, graph);

                return null;
            },
            static _ => default
        );

    public static RenderStep Of<TInput>(
        object part,
        string gem,
        RendersFrom<TInput> render,
        Func<StepInputs, TInput>? take
    )
        where TInput : struct =>
        new RenderStep<TInput, None>(
            part,
            gem,
            (in RenderFrame frame, RenderGraph graph, in TInput input) =>
            {
                render(frame, graph, input);

                return null;
            },
            take ?? (static inputs => inputs.Get<TInput>())
        );

    public static RenderStep Of<TOutput>(object part, string gem, RendersInto<TOutput> render)
        where TOutput : struct =>
        new RenderStep<None, TOutput>(
            part,
            gem,
            (in RenderFrame frame, RenderGraph graph, in None _) => render(frame, graph),
            static _ => default
        );

    public static RenderStep Of<TInput, TOutput>(
        object part,
        string gem,
        Renders<TInput, TOutput> render,
        Func<StepInputs, TInput>? take
    )
        where TInput : struct
        where TOutput : struct =>
        new RenderStep<TInput, TOutput>(part, gem, render, take ?? (static inputs => inputs.Get<TInput>()));

    public abstract void Run(in RenderFrame frame, RenderGraph graph);

    /// <summary>
    /// Reads from the steps of <paramref name="makers"/> that run before it, and finds what it lacks.
    /// </summary>
    public void Bind(IReadOnlyDictionary<Type, ImmutableArray<RenderStep>> makers)
    {
        Missing = null;
        ImmutableDictionary<Type, ImmutableArray<RenderStep>>.Builder bound = ImmutableDictionary.CreateBuilder<
            Type,
            ImmutableArray<RenderStep>
        >();
        foreach ((Type type, bool isTaken) in StepInputs.Asked)
        {
            ImmutableArray<RenderStep> before = GetMakers(makers, type);
            bound[type] = before;
            if (before.IsEmpty && isTaken && Missing is null)
            {
                Missing = type;
                Failure = ($"{Gem} lacks an input", $"It takes {type.Name}, which no listed gem makes before it.");
            }
        }

        StepInputs.Bind(bound.ToImmutable());
        ForgetMade();
    }

    /// <summary>
    /// The steps of <paramref name="makers"/> that make <paramref name="type"/> before this one.
    /// </summary>
    public ImmutableArray<RenderStep> GetMakers(IReadOnlyDictionary<Type, ImmutableArray<RenderStep>> makers, Type type)
    {
        if (!makers.TryGetValue(type, out ImmutableArray<RenderStep> chain))
            return [];

        int self = chain.IndexOf(this);

        return self < 0 ? chain : chain[..self];
    }

    protected abstract void ForgetMade();

    /// <summary>
    /// The side of a form that takes or makes nothing.
    /// </summary>
    internal readonly record struct None;
}

/// <summary>
/// A <see cref="RenderStep"/> that takes a <typeparamref name="TInput"/> and makes a <typeparamref name="TOutput"/>.
/// </summary>
internal sealed class RenderStep<TInput, TOutput>(
    object part,
    string gem,
    Renders<TInput, TOutput> render,
    Func<StepInputs, TInput> take
) : RenderStep(part, gem, StepInputs.Learn(take)), IMakes<TOutput>
    where TInput : struct
    where TOutput : struct
{
    public override Type? Output => typeof(TOutput) == typeof(None) ? null : typeof(TOutput);

    public TOutput? Made { get; private set; }

    public override void Run(in RenderFrame frame, RenderGraph graph)
    {
        Made = null;
        if (StepInputs.TryBuild(take, out TInput input))
            Made = render(frame, graph, input);
    }

    protected override void ForgetMade() => Made = null;
}
