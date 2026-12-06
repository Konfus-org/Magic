using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.ScreenSpaceReflections;

/// <summary>
/// The gem: its <see cref="Renderer"/> adds the screen-space reflections to each view's lit picture.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    /// <summary>
    /// Makes the gem's parts, and registers its debug view, <c>ScreenSpaceReflections.Raw</c>: the reflected light
    /// alone, which its pass writes in place of the lit picture.
    /// </summary>
    public EntryPoint(AssetManager assets, IGraphicsApi gpu, DebugViews debugViews)
    {
        Renderer = new Renderer(assets, gpu);
        Track(
            debugViews.Register(
                new DebugView(
                    "ScreenSpaceReflections",
                    "Raw",
                    DebugViewStage.Light,
                    "The light that the screen-space reflections add, alone."
                )
            )
        );
    }

    public Renderer Renderer { get; }
}
