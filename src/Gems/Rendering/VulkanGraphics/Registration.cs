using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Platform;
using Magic.Projects;
using Magic.Threading;

namespace Magic.VulkanGraphics;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.VulkanGraphicsSettings, "Rendering")
            .Settings(Contracts.Default.ValidationSettings, "Rendering.Validation")
            .Provides(static services => new GraphicsApi(
                services.Get<VulkanGraphicsSettings>(),
                services.Get<ValidationSettings>(),
                services.Get<App>(),
                services.Get<Threads>(),
                services.Get<IShaderCompiler>(),
                services.Get<Metrics>(),
                services.Find<IWindow>(),
                services.Get<Log>()
            ))
            .Provides<IGraphicsApi>(static services => services.Get<GraphicsApi>())
            .Command(static services => services.Get<GraphicsApi>().CreateVramQuery())
            .Command(static services => services.Get<GraphicsApi>().CreateGpuQuery());
}
