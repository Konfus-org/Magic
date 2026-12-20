using System.Collections.Immutable;
using System.ComponentModel;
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
/// <c>query DebugViews.All</c> lists the views and their identities. Set <c>DebugViews.Shown</c> to one of those
/// identities to show it, or to <c>null</c> to show the finished picture. The view is state of the run and is not
/// saved. The game thread writes it, and the render thread reads it at the start of each frame.
/// </para>
/// </remarks>
[Category("DebugViews")]
public sealed class DebugViews : ISettings
{
    private readonly Lock _lock = new();

    /// <summary>
    /// The view that shows; null for the finished picture.
    /// </summary>
    private volatile DebugView? _shown;

    internal DebugViews() { }

    /// <summary>
    /// Each registered view, in the order of registration.
    /// </summary>
    public ImmutableArray<DebugView> All { get; private set; } = [];

    /// <summary>
    /// The identity of the view that shows, or null for the finished picture.
    /// </summary>
    /// <remarks>
    /// An identity that no gem registered logs an error and leaves the view as it was.
    /// </remarks>
    public Guid? Shown
    {
        get => _shown?.Id;
        set
        {
            if (value is not { } id)
            {
                _shown = null;

                return;
            }

            if (Find(id) is { } view)
            {
                _shown = view;

                return;
            }

            Log.Error($"No debug view has the identity {id}. query DebugViews.All lists the identities.");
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
    /// It throws when a view with the same identity is registered. When the view ends while it shows, the finished
    /// picture shows again.
    /// </remarks>
    public Subscription Register(DebugView view)
    {
        lock (_lock)
        {
            if (Find(view.Id) is not null)
                throw new InvalidOperationException($"A debug view with the identity {view.Id} is already registered.");

            All = All.Add(view);
        }

        return new Subscription(() => Unregister(view));
    }

    private DebugView? Find(Guid id)
    {
        foreach (DebugView view in All)
        {
            if (view.Id == id)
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
