using System.Collections.Immutable;
using Magic.Graphics.Graph;

namespace Magic.Graphics.Steps;

/// <summary>
/// What a render step takes from the steps before it, by type: a gem builds the input of its step from it, as
/// <c>inputs =&gt; new SurfaceDrawInputs(inputs.Get&lt;RenderView&gt;(), inputs.Find&lt;MeshLevels&gt;())</c>.
/// </summary>
/// <remarks>
/// Core calls the gem's function once to learn what the step takes, and then once each frame before the step runs.
/// Without a value for each <see cref="Get{T}"/>, the step does not run that frame. Keep the function to the calls of
/// this class and a <c>new</c>.
/// </remarks>
public sealed class StepInputs
{
    // The types that the function asks for, while Core learns them; null after.
    private List<(Type Type, bool IsTaken)>? _asked;

    // The steps that make each type, in the order that they run, which this step reads from.
    private ImmutableDictionary<Type, ImmutableArray<RenderStep>> _makers = [];

    // Whether a Get of the build that runs now had no value.
    private bool _isLacking;

    private StepInputs() { }

    /// <summary>
    /// Each type that the step asks for: taken for a <see cref="Get{T}"/>, which the step cannot run without.
    /// </summary>
    internal ImmutableArray<(Type Type, bool IsTaken)> Asked { get; private set; } = [];

    /// <summary>
    /// What a step before this one made this frame, which the step cannot run without.
    /// </summary>
    public T Get<T>()
        where T : struct
    {
        if (Read<T>(isTaken: true) is { } made)
            return made;

        _isLacking = true;

        return default;
    }

    /// <summary>
    /// What a step before this one made this frame, or null while no step makes it.
    /// </summary>
    public T? Find<T>()
        where T : struct => Read<T>(isTaken: false);

    /// <summary>
    /// The inputs of the step that <paramref name="build"/> makes its input with, with what it asks for.
    /// </summary>
    internal static StepInputs Learn<TInput>(Func<StepInputs, TInput> build)
    {
        StepInputs inputs = new() { _asked = [] };
        build(inputs);
        inputs.Asked = [.. inputs._asked];
        inputs._asked = null;

        return inputs;
    }

    /// <summary>
    /// What the last of <paramref name="makers"/> that made a <typeparamref name="T"/> this frame made, or null.
    /// </summary>
    internal static T? ReadLast<T>(ImmutableArray<RenderStep> makers)
        where T : struct
    {
        for (int i = makers.Length - 1; i >= 0; i--)
        {
            if (makers[i] is RenderStep<T> { Made: { } made })
                return made;
        }

        return null;
    }

    /// <summary>
    /// Builds the input of the step with <paramref name="build"/>, or gives false when a <see cref="Get{T}"/> had no
    /// value.
    /// </summary>
    /// <remarks>
    /// When it gives false, the step does not run.
    /// </remarks>
    internal bool TryBuild<TInput>(Func<StepInputs, TInput> build, out TInput input)
    {
        _isLacking = false;
        input = build(this);

        return !_isLacking;
    }

    /// <summary>
    /// Reads from <paramref name="makers"/> from the next frame.
    /// </summary>
    internal void Bind(ImmutableDictionary<Type, ImmutableArray<RenderStep>> makers) => _makers = makers;

    private T? Read<T>(bool isTaken)
        where T : struct
    {
        if (_asked is not null)
        {
            _asked.Add((typeof(T), isTaken));

            return null;
        }

        return ReadLast<T>(_makers.GetValueOrDefault(typeof(T), []));
    }
}
