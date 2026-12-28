using Magic.Graphics.Shaders;

namespace Magic.Media;

/// <summary>
/// The source text of a Slang module, which a renderer compiles for its GPU.
/// </summary>
/// <remarks>
/// A module is named by its asset directory's root and its path, as <c>import DeferredRendering.Prepass;</c> or
/// <c>import Magic.Core.Heap;</c> (<see cref="ShaderModuleNames"/>). An asset names a shader that implements a contract
/// of the shader library (<c>docs/SHADERS.md</c>), such as a material. The other shaders are the passes of a renderer
/// and the modules that they share.
/// </remarks>
public sealed class Shader : IAsset<Shader>
{
    public required string Text { get; init; }
}
