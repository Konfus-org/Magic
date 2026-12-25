using System.IO;
using Magic.Media;

namespace Magic.Graphics.Shaders;

/// <summary>
/// A type an entry is specialised with: the struct <paramref name="Type"/> in <paramref name="Module"/>, which
/// implements the interface the entry's generic parameter asks for.
/// </summary>
public readonly record struct ShaderTypeArgument(AssetHandle<Shader> Module, string Type)
{
    /// <summary>
    /// The struct of the material shader <paramref name="module"/>, which has the name of the shader's file.
    /// </summary>
    public static ShaderTypeArgument CreateForMaterial(Assets assets, AssetHandle<Shader> module)
    {
        ArgumentNullException.ThrowIfNull(assets);

        return new(module, Path.GetFileNameWithoutExtension(assets.GetPath(module) ?? string.Empty));
    }
}
