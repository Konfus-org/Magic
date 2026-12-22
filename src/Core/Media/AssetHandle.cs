using System.Diagnostics.CodeAnalysis;

namespace Magic.Media;

/// <summary>
/// Names an asset of type <typeparamref name="T"/> by the id in its <c>.meta</c> sidecar, written
/// <c>{ "id": 3400 }</c>, so that its file can move or get a new name.
/// </summary>
/// <remarks>
/// It holds only the id, so a component that holds one stays plain unmanaged data. The compiler checks the type: a
/// texture's handle cannot go where a model's handle is necessary.
/// </remarks>
public readonly record struct AssetHandle<T>(ulong Id)
    where T : IAsset<T>
{
    /// <summary>
    /// No asset: what an empty material slot holds, or a camera drawing into the window.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1000:Do not declare static members on generic types",
        Justification = "Every nothing value is .None, and AssetHandle<Material>.None names the type it is none of."
    )]
    public static AssetHandle<T> None => default;

    /// <summary>
    /// Adds its id to <paramref name="ids"/>, unless it is <see cref="None"/>: for
    /// <see cref="IAsset{TSelf}.AddHandles"/>.
    /// </summary>
    public void AddTo(ISet<ulong> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (Id != 0)
            ids.Add(Id);
    }
}
