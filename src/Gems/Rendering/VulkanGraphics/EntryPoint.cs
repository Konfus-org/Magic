using Magic.Graphics.Shaders;
using Magic.Platform;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;

namespace Magic.VulkanGraphics;

/// <summary>
/// The gem: it makes the <see cref="GraphicsApi"/> over its <see cref="Settings"/>, whose <c>gpu</c> subject of
/// <c>query</c> prints the GPU that draws.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    public EntryPoint(
        VulkanGraphicsSettings settings,
        ValidationSettings validation,
        App app,
        Threads threads,
        IShaderCompiler compiler,
        IWindow? window = null
    )
    {
        Settings = settings;
        Validation = validation;
        GraphicsApi = new(settings, validation, app, threads, compiler, window);
        Track(GraphicsApi);
    }

    /// <summary>
    /// How frames reach the window, and the GPU that draws them. Game thread.
    /// </summary>
    public VulkanGraphicsSettings Settings { get; }

    /// <summary>
    /// What the validation layer checks. Game thread.
    /// </summary>
    public ValidationSettings Validation { get; }

    public GraphicsApi GraphicsApi { get; }
}
