using System.Collections.Immutable;
using System.Linq;
using Magic.Graphics.Graph;

namespace Magic.Graphics.Features;

// One render form of a part of a gem, as the gem's registration gives it: what it takes, what it makes, and how it
// runs.
internal abstract class RenderFeature(object part, string gem, FeatureInputs inputs)
{
    public object Part { get; } = part;

    public string Gem { get; } = gem;

    public string LacksResource { get; } = $"{gem} lacks a resource";

    public string LacksShader { get; } = $"{gem} lacks a shader";

    // The type that it makes, or null for none.
    public abstract Type? Output { get; }

    // The types that it takes from the features before it.
    public ImmutableArray<Type> Inputs { get; } = [.. inputs.Asked.Select(static input => input.Type)];

    public Type? Missing { get; private set; }

    public double? RetrySec { get; set; }

    public (string What, string Reason) Failure { get; set; }

    public RenderFeature Last
    {
        get => field ?? this;
        set;
    }

    public long Ticks { get; set; }

    protected FeatureInputs FeatureInputs { get; } = inputs;

    // A feature that takes and makes nothing.
    public static RenderFeature Create(object part, string gem, Renders render) =>
        new RenderFeature<None, None>(
            part,
            gem,
            (in RenderFrame frame, RenderGraph graph, in None _) =>
            {
                render(frame, graph);

                return null;
            },
            static _ => default
        );

    public static RenderFeature Create<TInput>(
        object part,
        string gem,
        RendersFrom<TInput> render,
        Func<FeatureInputs, TInput>? take
    )
        where TInput : struct =>
        new RenderFeature<TInput, None>(
            part,
            gem,
            (in RenderFrame frame, RenderGraph graph, in TInput input) =>
            {
                render(frame, graph, input);

                return null;
            },
            take ?? (static inputs => inputs.Get<TInput>())
        );

    public static RenderFeature Create<TOutput>(object part, string gem, RendersInto<TOutput> render)
        where TOutput : struct =>
        new RenderFeature<None, TOutput>(
            part,
            gem,
            (in RenderFrame frame, RenderGraph graph, in None _) => render(frame, graph),
            static _ => default
        );

    public static RenderFeature Create<TInput, TOutput>(
        object part,
        string gem,
        Renders<TInput, TOutput> render,
        Func<FeatureInputs, TInput>? take
    )
        where TInput : struct
        where TOutput : struct =>
        new RenderFeature<TInput, TOutput>(part, gem, render, take ?? (static inputs => inputs.Get<TInput>()));

    public abstract void Run(in RenderFrame frame, RenderGraph graph);

    // Reads from the features of makers that run before it, and finds what it lacks.
    public void Bind(IReadOnlyDictionary<Type, ImmutableArray<RenderFeature>> makers)
    {
        Missing = null;
        ImmutableDictionary<Type, ImmutableArray<RenderFeature>>.Builder bound = ImmutableDictionary.CreateBuilder<
            Type,
            ImmutableArray<RenderFeature>
        >();
        foreach ((Type type, bool isTaken) in FeatureInputs.Asked)
        {
            ImmutableArray<RenderFeature> before = GetMakers(makers, type);
            bound[type] = before;
            if (before.IsEmpty && isTaken && Missing is null)
            {
                Missing = type;
                Failure = ($"{Gem} lacks an input", $"It takes {type.Name}, which no listed gem makes before it.");
            }
        }

        FeatureInputs.Bind(bound.ToImmutable());
        ForgetMade();
    }

    // The features of makers that make type before this one.
    public ImmutableArray<RenderFeature> GetMakers(
        IReadOnlyDictionary<Type, ImmutableArray<RenderFeature>> makers,
        Type type
    )
    {
        if (!makers.TryGetValue(type, out ImmutableArray<RenderFeature> chain))
            return [];

        int self = chain.IndexOf(this);

        return self < 0 ? chain : chain[..self];
    }

    protected abstract void ForgetMade();

    // The side of a form that takes or makes nothing.
    public readonly record struct None;
}

// A RenderFeature that makes a TOutput for the features after it.
internal abstract class RenderFeature<TOutput>(object part, string gem, FeatureInputs inputs)
    : RenderFeature(part, gem, inputs)
    where TOutput : struct
{
    public override Type? Output => typeof(TOutput) == typeof(None) ? null : typeof(TOutput);

    // What it made this frame, or null.
    public TOutput? Made { get; protected set; }

    protected override void ForgetMade() => Made = null;
}

// A RenderFeature that takes a TInput and makes a TOutput.
internal sealed class RenderFeature<TInput, TOutput>(
    object part,
    string gem,
    Renders<TInput, TOutput> render,
    Func<FeatureInputs, TInput> take
) : RenderFeature<TOutput>(part, gem, FeatureInputs.Learn(take))
    where TInput : struct
    where TOutput : struct
{
    public override void Run(in RenderFrame frame, RenderGraph graph)
    {
        Made = null;
        if (FeatureInputs.TryBuild(take, out TInput input))
            Made = render(frame, graph, input);
    }
}
