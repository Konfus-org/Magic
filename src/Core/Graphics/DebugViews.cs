using System.Collections.Immutable;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Magic.Configuration;
using Magic.Debugging;
using Magic.Utils;

namespace Magic.Graphics;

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
/// <c>query DebugViews.All</c> lists the views, and <c>set DebugViews.Shown ShadowMaps.Cascades</c> shows one;
/// <c>set DebugViews.Shown Final</c> shows the finished picture again. The view is state of the run and is not saved.
/// The game thread writes it, and the render thread reads it at the start of each frame.
/// </para>
/// </remarks>
[Category("DebugViews")]
public sealed class DebugViews : IRuntimeState
{
    /// <summary>
    /// The key that <see cref="Shown"/> has while no view shows: the finished picture.
    /// </summary>
    public const string Final = "Final";

    private readonly Lock _lock = new();

    /// <summary>
    /// The view that shows, boxed so that the render thread reads all of it in one read; null for the finished
    /// picture.
    /// </summary>
    private volatile StrongBox<DebugView>? _shown;

    internal DebugViews() { }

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
        get => _shown?.Value.Key ?? Final;
        set
        {
            if (value == Final)
            {
                _shown = null;

                return;
            }

            if (Find(value) is { } view)
            {
                _shown = new StrongBox<DebugView>(view);

                return;
            }

            Log.Error($"No debug view has the key {value}. query DebugViews.All lists the keys.");
        }
    }

    /// <summary>
    /// The view that shows, for the frame that starts; null for the finished picture. Render thread.
    /// </summary>
    internal DebugView? ShownView => _shown?.Value;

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
            if (_shown?.Value == view)
                _shown = null;
        }
    }
}
