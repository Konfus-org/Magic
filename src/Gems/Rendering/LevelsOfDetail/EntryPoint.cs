using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.LevelsOfDetail;

/// <summary>
/// The gem: <see cref="Renderer"/> makes the levels of detail of the scene's meshes with meshoptimizer, and keeps them
/// on the GPU for the culling.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    public EntryPoint(AssetManager assets, IGraphicsApi gpu)
    {
        Renderer = new Renderer(assets, gpu);
        Track(Renderer);
    }

    public Renderer Renderer { get; }
}
