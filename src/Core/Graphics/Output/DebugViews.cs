using System.Collections.Immutable;
using Magic.Debugging;
using Magic.Graphics.Steps;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Graphics.Output;

/// <summary>
/// The debug views that the gems registered, and the one that the window shows in place of the finished picture, under
/// the console path <c>DebugViews</c>.
/// </summary>
/// <remarks>
/// <para>
/// Each gem registers the views of its own data, so no gem holds a list of another gem's views. A step reads the view
/// that shows from <see cref="RenderFrame.DebugView"/> and draws it when it is one of its own.
/// </para>
/// <para>
/// <c>query DebugViews.All</c> lists the views, and <c>set DebugViews.Shown Output.Depth</c> shows one;
/// <c>set DebugViews.Shown Final</c> shows the finished picture again. The view is state of the run and is not saved.
/// The game thread writes it, and the render thread reads it at the start of each frame.
/// </para>
/// </remarks>
public sealed class DebugViews : ISettings<DebugViews>
{
    /// <summary>
    /// The key that <see cref="Shown"/> has while no view shows: the finished picture.
    /// </summary>
    public const string Final = "Final";

    private readonly Lock _lock = new();

    /// <summary>
    /// The view that shows; null for the finished picture.
    /// </summary>
    private volatile DebugView? _shown;

    internal DebugViews() { }

    /// <inheritdoc/>
    public static SettingsKeys Keys { get; } = new("DebugViews");

    /// <summary>
    /// Each registered view, in the order of registration.
    /// </summary>
    public ImmutableArray<DebugView> All { get; private set; } = [];

    /// <summary>
    /// The key of the view that shows, or <see cref="Final"/> while none does.
    /// </summary>
    /// <remarks>
    /// A key that no gem registered logs an error and leaves the view as it was.
    /// </remarks>
    public string Shown
    {
        get => _shown?.Key ?? Final;
        set
        {
            if (value == Final)
            {
                _shown = null;

                return;
            }

            if (Find(value) is { } view)
            {
                _shown = view;

                return;
            }

            Log.Error($"No debug view has the key {value}. query DebugViews.All lists the keys.");
        }
    }

    /// <summary>
    /// The view that shows, for the frame that starts; null for the finished picture. Render thread.
    /// </summary>
    internal DebugView? ShownView => _shown;

    /// <summary>
    /// Adds <paramref name="view"/> to the views until the subscription ends. Call it as the gem is made.
    /// </summary>
    /// <remarks>
    /// It throws when a view with the same key is registered. When the view ends while it shows, the finished picture
    /// shows again.
    /// </remarks>
    public Subscription Register(DebugView view)
    {
        lock (_lock)
        {
            if (Find(view.Key) is not null)
                throw new InvalidOperationException($"A debug view with the key {view.Key} is already registered.");

            All = All.Add(view);
        }

        return new Subscription(() => Unregister(view));
    }

    private DebugView? Find(string key)
    {
        foreach (DebugView view in All)
        {
            if (view.Key == key)
                return view;
        }

        return null;
    }

    private void Unregister(DebugView view)
    {
        lock (_lock)
        {
            All = All.Remove(view);
            if (_shown == view)
                _shown = null;
        }
    }
}
