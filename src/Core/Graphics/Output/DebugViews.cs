using System.Collections.Immutable;
using System.Linq;
using Magic.Debugging;
using Magic.Graphics.Steps;
using Magic.Utils;

namespace Magic.Graphics.Output;

/// <summary>
/// The debug views that the gems registered, and the one that the window shows in place of the finished picture, under
/// the CLI path <c>Debug.Views</c>.
/// </summary>
/// <remarks>
/// <para>
/// Each gem registers the views of its own data, so no gem holds a list of another gem's views. A step reads the view
/// that shows from <see cref="RenderFrame.DebugView"/> and draws it when it is one of its own.
/// </para>
/// <para>
/// <c>query Debug.Views.All</c> lists the views, and <c>set Debug.Views.Shown Output.Depth</c> shows one;
/// <c>set Debug.Views.Shown Final</c> shows the finished picture again. The view is state of the run and is not saved.
/// The game thread writes it, and the render thread reads it at the start of each frame.
/// </para>
/// </remarks>
public sealed class DebugViews
{
    /// <summary>
    /// The key that <see cref="Shown"/> has while no view shows: the finished picture.
    /// </summary>
    public const string Final = "Final";

    // Each change puts a new array here in one step, so a reader on any thread sees a whole one.
    private ImmutableArray<Registered> _registered = [];

    // The view that shows; null for the finished picture.
    private volatile DebugView? _shown;

    private readonly Log _log;

    internal DebugViews(Log log) => _log = log;

    /// <summary>
    /// Each registered view, in the order of registration.
    /// </summary>
    public ImmutableArray<DebugView> All => [.. _registered.Select(static registered => registered.View)];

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

            if (Find(value) is { } found)
            {
                _shown = found.View;

                return;
            }

            _log.Error($"No debug view has the key {value}. query Debug.Views.All lists the keys.");
        }
    }

    /// <summary>
    /// The view that shows, for the frame that starts; null for the finished picture.
    /// </summary>
    /// <remarks>
    /// Render thread.
    /// </remarks>
    internal DebugView? ShownView => _shown;

    /// <summary>
    /// Adds the debug views that <paramref name="gem"/> gives, until the subscription is disposed when the gem ends.
    /// </summary>
    /// <remarks>
    /// The first view of a key keeps it, and another one is an error. When a view ends while it shows, the finished
    /// picture shows again. Call it on the game thread.
    /// </remarks>
    internal Subscription Register(string gem, IEnumerable<DebugView> views)
    {
        List<Registered> added = [];
        foreach (DebugView view in views)
        {
            if (Find(view.Key) is { } first)
            {
                _log.Error(
                    $"The debug view {view.Key} of {gem} was not added: more than one debug view is named {view.Key}: they are of {first.Gem} and {gem}."
                );

                continue;
            }

            Registered registered = new(gem, view);
            _registered = _registered.Add(registered);
            added.Add(registered);
        }

        return new Subscription(() =>
        {
            _registered = _registered.RemoveRange(added);
            foreach (Registered registered in added)
            {
                Interlocked.CompareExchange(ref _shown, null, registered.View);
            }
        });
    }

    private Registered? Find(string key) => _registered.FirstOrDefault(registered => registered.View.Key == key);

    // A view, and the gem that gave it.
    private sealed record Registered(string Gem, DebugView View);
}
