using Magic.Media;

namespace Magic.Graphics.Shaders;

/// <summary>
/// A type an entry is specialised with: the struct <paramref name="Type"/> in <paramref name="Module"/>, which
/// implements the interface the entry's generic parameter asks for.
/// </summary>
public readonly record struct ShaderTypeArgument(AssetHandle<Shader> Module, string Type);
