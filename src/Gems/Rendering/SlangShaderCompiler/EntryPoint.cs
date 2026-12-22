using Magic.Files;
using Magic.Media;
using Magic.Utils;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// The gem: it makes the <see cref="ShaderCompiler"/> over its <see cref="SlangShaderCompilerSettings"/>.
/// </summary>
public sealed class EntryPoint : Disposable
{
    public EntryPoint(App app, Assets assets, BuildCache buildCache, SlangShaderCompilerSettings settings)
    {
        ShaderCompiler = new ShaderCompiler(app, assets, buildCache, settings);
        Track(ShaderCompiler);
    }

    public ShaderCompiler ShaderCompiler { get; }
}
