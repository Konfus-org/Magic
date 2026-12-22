using Magic.Files;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Projects;

namespace Magic.SlangShaderCompiler;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(SlangShaderCompilerJson.Default);
        gem.Settings<SlangShaderCompilerSettings>(
            new("Rendering")
            {
                Restart =
                [
                    nameof(SlangShaderCompilerSettings.ShaderOptimization),
                    nameof(SlangShaderCompilerSettings.MaxCompilers),
                ],
            }
        );
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<App>(),
                services.Get<Assets>(),
                services.Get<BuildCache>(),
                services.Get<SlangShaderCompilerSettings>()
            ))
            .Provides<IShaderCompiler>(static made => made.ShaderCompiler);
    }
}
