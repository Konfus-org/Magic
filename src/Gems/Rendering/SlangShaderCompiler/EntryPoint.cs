using Magic.Files;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// The gem: it makes the <see cref="ShaderCompiler"/> over its <see cref="Settings"/>.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    public EntryPoint(App app, Assets assets, BuildCache buildCache, SlangShaderCompilerSettings settings)
    {
        Settings = settings;
        ShaderCompiler = new ShaderCompiler(app, assets, buildCache, settings);
        Track(ShaderCompiler);
    }

    public SlangShaderCompilerSettings Settings { get; }

    public ShaderCompiler ShaderCompiler { get; }
}
