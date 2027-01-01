using Magic.Debugging;
using Magic.Gem;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Platform;
using Magic.Threading;

namespace Magic.VulkanGraphics;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.VulkanGraphicsSettings, "Rendering")
            .Settings(JsonTypes.Default.ValidationSettings, "Rendering.Validation")
            .Provides(static services => new GraphicsApi(
                services.Get<App>(),
                services.Get<Threads>(),
                services.Get<IShaderCompiler>(),
                services.Get<Metrics>(),
                services.Find<IWindow>(),
                services.Get<VulkanGraphicsSettings>(),
                services.Get<ValidationSettings>(),
                services.Get<TimeProvider>(),
                services.Get<Log>()
            ))
            .Provides<IGraphicsApi>(static services => services.Get<GraphicsApi>())
            .Command(static services => services.Get<GraphicsApi>().CreateVramQuery())
            .Command(static services => services.Get<GraphicsApi>().CreateGpuQuery());
}
