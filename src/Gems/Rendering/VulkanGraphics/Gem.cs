using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Platform;
using Magic.Projects;
using Magic.Threading;

namespace Magic.VulkanGraphics;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(VulkanGraphicsJson.Default);
        gem.Settings(VulkanGraphicsJson.Default.VulkanGraphicsSettings);
        gem.Settings(VulkanGraphicsJson.Default.ValidationSettings);
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<VulkanGraphicsSettings>(),
                services.Get<ValidationSettings>(),
                services.Get<App>(),
                services.Get<Threads>(),
                services.Get<IShaderCompiler>(),
                services.Find<IWindow>()
            ))
            .Provides<IGraphicsApi>(static made => made.GraphicsApi)
            .Command(static made => made.GraphicsApi.CreateVram())
            .Command(static made => made.GraphicsApi.CreateGpu());
    }
}
