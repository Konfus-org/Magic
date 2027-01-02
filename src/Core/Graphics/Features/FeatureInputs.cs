using System.Collections.Immutable;

namespace Magic.Graphics.Features;

/// <summary>
/// What a render feature takes from the features before it, by type: a gem builds the input of its feature from it, as
/// <c>inputs =&gt; new SurfaceDrawInputs(inputs.Get&lt;RenderView&gt;(), inputs.Find&lt;MeshLevels&gt;())</c>.
/// </summary>
/// <remarks>
/// Core calls the gem's function once to learn what the feature takes, and then once each frame before the feature
/// runs. Without a value for each <see cref="Get{T}"/>, the feature does not run that frame. Keep the function to the
/// calls of this class and a <c>new</c>.
/// </remarks>
public sealed class FeatureInputs
{
    // The types that the function asks for, while Core learns them; null after.
    private List<(Type Type, bool IsTaken)>? _asked;

    // The features that make each type, in the order that they run, which this feature reads from.
    private ImmutableDictionary<Type, ImmutableArray<RenderFeature>> _makers = [];

    // Whether a Get of the build that runs now had no value.
    private bool _isLacking;

    private FeatureInputs() { }

    // Each type that the feature asks for: taken for a Get, which the feature cannot run without.
    internal ImmutableArray<(Type Type, bool IsTaken)> Asked { get; private set; } = [];

    /// <summary>
    /// What a feature before this one made this frame, which the feature cannot run without.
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
    /// What a feature before this one made this frame, or null while no feature makes it.
    /// </summary>
    public T? Find<T>()
        where T : struct => Read<T>(isTaken: false);

    // The inputs of the feature that build makes its input with, with what it asks for.
    internal static FeatureInputs Learn<TInput>(Func<FeatureInputs, TInput> build)
    {
        FeatureInputs inputs = new() { _asked = [] };
        build(inputs);
        inputs.Asked = [.. inputs._asked];
        inputs._asked = null;

        return inputs;
    }

    // What the last of makers that made a T this frame made, or null.
    internal static T? ReadLast<T>(ImmutableArray<RenderFeature> makers)
        where T : struct
    {
        for (int i = makers.Length - 1; i >= 0; i--)
        {
            if (makers[i] is RenderFeature<T> { Made: { } made })
                return made;
        }

        return null;
    }

    // Builds the input of the feature with build, or gives false when a Get had no
    // value.
    // When it gives false, the feature does not run.
    internal bool TryBuild<TInput>(Func<FeatureInputs, TInput> build, out TInput input)
    {
        _isLacking = false;
        input = build(this);

        return !_isLacking;
    }

    // Reads from makers from the next frame.
    internal void Bind(ImmutableDictionary<Type, ImmutableArray<RenderFeature>> makers) => _makers = makers;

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
