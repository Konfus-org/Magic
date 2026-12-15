namespace Magic.Graphics.Shaders;

/// <summary>
/// An entry compiled for the GPU: its SPIR-V and the reflection data a renderer needs.
/// </summary>
public sealed class CompiledShader
{
    public required ReadOnlyMemory<byte> Spirv { get; init; }

    public required string EntryPoint { get; init; }

    /// <summary>
    /// A compute entry's threads per group along each axis; 0 for another stage.
    /// </summary>
    public uint GroupSizeX { get; init; }

    public uint GroupSizeY { get; init; }

    public uint GroupSizeZ { get; init; }
}
