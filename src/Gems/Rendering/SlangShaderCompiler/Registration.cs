using Magic.Debugging;
using Magic.Files;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Projects;

namespace Magic.SlangShaderCompiler;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.SlangShaderCompilerSettings, "Rendering")
            .Provides<IShaderCompiler>(static services => new ShaderCompiler(
                services.Get<App>(),
                services.Get<Assets>(),
                services.Get<BuildCache>(),
                services.Get<Metrics>(),
                services.Get<SlangShaderCompilerSettings>(),
                services.Get<Log>()
            ));
}
