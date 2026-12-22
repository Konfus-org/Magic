using Magic.Graphics.Shaders;
using Magic.Platform;
using Magic.Threading;
using Magic.Utils;

namespace Magic.VulkanGraphics;

/// <summary>
/// The gem: it makes the <see cref="GraphicsApi"/> over its <see cref="VulkanGraphicsSettings"/>, whose <c>gpu</c>
/// subject of <c>query</c> prints the GPU that draws.
/// </summary>
public sealed class EntryPoint : Disposable
{
    public EntryPoint(
        VulkanGraphicsSettings settings,
        ValidationSettings validation,
        App app,
        Threads threads,
        IShaderCompiler compiler,
        IWindow? window
    )
    {
        GraphicsApi = new(settings, validation, app, threads, compiler, window);
        Track(GraphicsApi);
    }

    public GraphicsApi GraphicsApi { get; }
}
