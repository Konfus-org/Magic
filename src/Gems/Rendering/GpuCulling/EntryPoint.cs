using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.GpuCulling;

/// <summary>
/// The gem: GPU instance culling for each view, with Bevy's two-phase occlusion culling.
/// </summary>
/// <remarks>
/// <see cref="Renderer"/> culls the instances of each view and writes the draws that the forward renderer draws.
/// </remarks>
public sealed class EntryPoint(GpuCullingSettings settings, IGraphicsApi gpu, AssetManager assets) : Disposable, IGem
{
    /// <summary>
    /// The error on screen that a level of detail may have.
    /// </summary>
    public GpuCullingSettings Settings { get; } = settings;

    public Renderer Renderer { get; } = new Renderer(settings, gpu, assets);
}
