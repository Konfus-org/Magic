using Magic.Graphics.Output;
using Magic.Graphics.Resources;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.DeferredRendering;

/// <summary>
/// The gem: the deferred renderer, which holds the G-buffer of each of Core's views and draws the surfaces into it.
/// </summary>
/// <remarks>
/// <see cref="Renderer"/> makes the G-buffer of each view, draws the prepass into it, lights it, and gives them to the
/// gems that read it. <see cref="Importer"/> reads the table of the rect lights.
/// </remarks>
public sealed class EntryPoint : Disposable, IGem
{
    /// <summary>
    /// Makes the renderer, and registers the debug views of its shading (<see cref="DeferredDebugViews"/>).
    /// </summary>
    public EntryPoint(DeferredRenderingSettings settings, GpuResources gpu, Assets assets, DebugViews debugViews)
    {
        Settings = settings;
        Renderer = new Renderer(settings, gpu, assets);
        Importer = new Importer();
        foreach (DebugView view in DeferredDebugViews.Views)
        {
            Track(debugViews.Register(view));
        }
    }

    /// <summary>
    /// The ambient light and the ambient floor. Game thread.
    /// </summary>
    public DeferredRenderingSettings Settings { get; }

    public Renderer Renderer { get; }

    public Importer Importer { get; }
}
