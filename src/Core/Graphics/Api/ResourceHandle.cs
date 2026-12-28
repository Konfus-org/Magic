namespace Magic.Graphics.Api;

/// <summary>
/// Names a texture or a buffer that Core makes and keeps, as <typeparamref name="T"/> says.
/// </summary>
/// <remarks>
/// It is only the name and the view, with no table behind it. So a gem declares each one once, as a
/// <c>static readonly</c> field of its resources class, and each run asks for its own resource with it. Two gems that
/// declare one name ask for one resource. The name is the label that a GPU debugger and <c>query resources</c> show.
/// </remarks>
public readonly record struct ResourceHandle<T>
    where T : struct
{
    // Null in the default handle, which names nothing.
    private readonly string? _name;

    private readonly int _view;

    /// <summary>
    /// The handle of the resource named <paramref name="name"/>.
    /// </summary>
    public ResourceHandle(string name) => _name = name;

    private ResourceHandle(string? name, int view)
    {
        _name = name;
        _view = view;
    }

    /// <summary>
    /// The name, with the view in each view after the first.
    /// </summary>
    /// <remarks>
    /// It formats text for such a view, so a frame does not read it.
    /// </remarks>
    public string Name => _view == 0 ? _name ?? string.Empty : $"{_name}, view {_view}";

    /// <summary>
    /// The resource of view <paramref name="view"/>: itself in the first view, and a resource of its own, named for
    /// the view, in each view after it.
    /// </summary>
    public ResourceHandle<T> ForView(int view) => view == 0 ? this : new ResourceHandle<T>(_name, view);

    public override string ToString() => Name;
}
