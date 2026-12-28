namespace Magic.Graphics.Shaders;

/// <summary>
/// One field of a shader's struct as a buffer lays it out: name, byte offset, size and struct name.
/// </summary>
/// <remarks>
/// <paramref name="Struct"/> names the field's struct, such as <c>TextureRef</c>. It is empty for a number or a
/// vector.
/// </remarks>
public readonly record struct ShaderField(string Name, uint Offset, uint Bytes, string Struct);
