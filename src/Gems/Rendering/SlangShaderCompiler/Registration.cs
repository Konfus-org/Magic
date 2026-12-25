using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics.Shaders;
using Magic.Media;

namespace Magic.SlangShaderCompiler;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(JsonTypes.Default.SlangShaderCompilerSettings, "Rendering")
            .Provides<IShaderCompiler>(static services => new ShaderCompiler(
                services.Get<App>(),
                services.Get<Assets>(),
                services.Get<BuildCache>(),
                services.Get<Metrics>(),
                services.Get<SlangShaderCompilerSettings>(),
                services.Get<Log>()
            ));
}
