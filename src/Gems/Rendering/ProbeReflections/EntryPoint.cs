using Magic.Ecs;
using Magic.Graphics.Output;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.ProbeReflections;

/// <summary>
/// The gem: reflection probes. Each frame it gives the probes of the world to its renderer.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    private readonly IEcs _ecs;

    /// <summary>
    /// Makes the gem, and registers its debug view, <c>ProbeReflections.Faces</c>.
    /// </summary>
    public EntryPoint(Assets assets, IEcs ecs, DebugViews debugViews)
    {
        _ecs = ecs;
        Renderer = new Renderer(assets);
        Track(debugViews.Register(Renderer.FacesView));
    }

    /// <summary>
    /// The cube of each probe that a view sees, and its light for the shading. Render thread.
    /// </summary>
    public Renderer Renderer { get; }

    public void LateUpdate(in Frame frame) => Renderer.Publish(_ecs);
}
