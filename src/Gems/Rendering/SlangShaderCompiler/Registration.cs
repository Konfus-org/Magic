using Magic.Debugging;
using Magic.Gem;
using Magic.Graphics.Shaders;
using Magic.Media;

namespace Magic.SlangShaderCompiler;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.SlangShaderCompilerSettings, "Rendering")
            .Provides(static services => new ShaderCompiler(
                services.Get<Assets>(),
                services.Get<AssetCache>(),
                services.Get<Metrics>(),
                services.Get<SlangShaderCompilerSettings>(),
                SlangWorkers.GetWorkerCount(
                    Environment.ProcessorCount,
                    services.Get<SlangShaderCompilerSettings>().MaxCompileWorkers
                ),
                services.Get<TimeProvider>(),
                services.Get<Log>(),
                services.Get<App>().Lifetime
            ))
            .Provides<IShaderCompiler>(static services => services.Get<ShaderCompiler>());
}
