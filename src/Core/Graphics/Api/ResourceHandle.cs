using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Magic.Utils;

namespace Magic.Graphics.Api;

/// <summary>
/// Names a texture or a buffer that Core makes and keeps, as <typeparamref name="T"/> says. A gem declares each one
/// once, as a <c>static readonly</c> field of its resources class, and asks for the resource with it.
/// </summary>
/// <remarks>
/// It holds only an ID. The same name gives the same ID, so two gems that declare one name ask for one resource. The
/// name is the label that a GPU debugger and <c>query resources</c> show.
/// </remarks>
public readonly record struct ResourceHandle<T>
    where T : struct
{
    /// <summary>
    /// The ID of the resource named <paramref name="name"/>.
    /// </summary>
    public ResourceHandle(string name) => Id = ResourceNames.GetId(name);

    private ResourceHandle(int id) => Id = id;

    /// <summary>
    /// No resource.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1000:Do not declare static members on generic types",
        Justification = "Every nothing value is .None, as AssetHandle<T>.None."
    )]
    public static ResourceHandle<T> None => default;

    public int Id { get; }

    public string Name => Id == 0 ? string.Empty : ResourceNames.Get(Id);

    /// <summary>
    /// The resource of view <paramref name="view"/>: itself in the first view, and a resource of its own, named for
    /// the view, in each view after it.
    /// </summary>
    public ResourceHandle<T> ForView(int view) =>
        view == 0 ? this : new ResourceHandle<T>(ResourceNames.GetId(Id, view));

    public override string ToString() => Name;
}

/// <summary>
/// The names of the resources, by ID, for <see cref="ResourceHandle{T}"/>.
/// </summary>
internal static class ResourceNames
{
    private static readonly ValueIds<string> _names = new();

    /// <summary>
    /// The ID of each resource of a view after the first, by the resource's ID and the view, made once, so a frame
    /// formats no text.
    /// </summary>
    private static readonly ConcurrentDictionary<(int Id, int View), int> _ofViews = [];

    public static int GetId(string name) => _names.GetId(name);

    public static int GetId(int id, int view) =>
        _ofViews.GetOrAdd((id, view), static key => _names.GetId($"{_names.Get(key.Id)}, view {key.View}"));

    public static string Get(int id) => _names.Get(id);
}
