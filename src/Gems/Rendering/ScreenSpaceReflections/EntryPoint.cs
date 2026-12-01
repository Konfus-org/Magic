using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.ScreenSpaceReflections;

/// <summary>
/// The gem: its <see cref="Renderer"/> adds the screen-space reflections to each view's lit picture, as its
/// <see cref="Settings"/> say.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    /// <summary>
    /// Makes the gem's parts, and registers its debug view, <c>ScreenSpaceReflections.Raw</c>: the reflected light
    /// alone, which its pass writes in place of the lit picture.
    /// </summary>
    public EntryPoint(
        ScreenSpaceReflectionsSettings settings,
        AssetManager assets,
        IGraphicsApi gpu,
        DebugViews debugViews
    )
    {
        Settings = settings;
        Renderer = new Renderer(settings, assets, gpu);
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

    /// <summary>
    /// The roughness range and the march, which the renderer reads each frame. Game thread.
    /// </summary>
    public ScreenSpaceReflectionsSettings Settings { get; }

    public Renderer Renderer { get; }
}
