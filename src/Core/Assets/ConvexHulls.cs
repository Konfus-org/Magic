using System.Collections.Concurrent;
using Magic.Debugging;
using Magic.Utils;

namespace Magic.Assets;

/// <summary>
/// The <see cref="ConvexHull"/> of each model that was asked for, made one time on a worker thread.
/// </summary>
/// <remarks>
/// Any thread can ask. A model that fails logs its error one time and has no shape.
/// </remarks>
public sealed class ConvexHulls(AssetManager assets)
{
    /// <summary>
    /// The shape of each model, or null while it loads and after it failed.
    /// </summary>
    private readonly ConcurrentDictionary<ulong, ConvexHull?> _hulls = new();

    /// <summary>
    /// Gets the shape of <paramref name="model"/>. False while it loads, which the first ask starts, and when the model
    /// has no convex shape.
    /// </summary>
    public bool TryGet(Handle<Model> model, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ConvexHull? hull)
    {
        if (_hulls.TryGetValue(model.Id, out hull))
            return hull is not null;

        if (_hulls.TryAdd(model.Id, null))
            _ = LoadAsync(model);

        return false;
    }

    private async Task LoadAsync(Handle<Model> model)
    {
        Result<Model> loaded = await assets.LoadAsync(model, null, CancellationToken.None).ConfigureAwait(false);
        Result<ConvexHull> hull = loaded.Ok ? ConvexHull.Create(loaded.Value) : Result.Failure(loaded.Error);
        if (hull.Ok)
            _hulls[model.Id] = hull.Value;
        else
            Log.Error(
                $"The model {assets.GetPath(model) ?? $"with id {model.Id}"} gives no convex shape: {hull.Error}"
            );
    }
}
