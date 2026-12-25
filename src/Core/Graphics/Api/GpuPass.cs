using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;

namespace Magic.Graphics.Api;

/// <summary>
/// What a pass does, which picks the commands it may hold.
/// </summary>
public enum GpuPassKind : byte
{
    /// <summary>
    /// Dispatches of <see cref="GpuPass.Shader"/>, with the constants they take.
    /// </summary>
    Compute,

    /// <summary>
    /// Draws with <see cref="GpuPass.DrawShaders"/> into <see cref="GpuPass.Targets"/>, with the constants, scissors
    /// and index buffer they take.
    /// </summary>
    Draw,

    /// <summary>
    /// Copies, blits and fills.
    /// </summary>
    Transfer,
}

/// <summary>
/// One pass: a timed debug group with the resources it uses and its commands.
/// </summary>
/// <remarks>
/// The GPU provider puts in the barriers for its uses before any of its commands runs.
/// </remarks>
public readonly record struct GpuPass
{
    public GpuPass() { }

    public required string Name { get; init; }

    /// <summary>
    /// What the pass does, from the shaders it binds: none for a transfer pass.
    /// </summary>
    public GpuPassKind Kind
    {
        get
        {
            if (DrawShaders is not null)
                return GpuPassKind.Draw;

            return Shader is not null ? GpuPassKind.Compute : GpuPassKind.Transfer;
        }
    }

    public ReadOnlyMemory<GpuUse> Uses { get; init; }

    public ReadOnlyMemory<GpuCommand> Commands { get; init; }

    /// <summary>
    /// What a <see cref="GpuPassKind.Draw"/> pass draws into.
    /// </summary>
    public GpuRenderTargets Targets { get; init; }

    /// <summary>
    /// The compute shader bound before the commands.
    /// </summary>
    /// <remarks>
    /// The frame leaves the pass out while the shader is not built.
    /// </remarks>
    public ShaderEntry? Shader { get; init; }

    /// <summary>
    /// The shaders of a draw pass, bound before the commands.
    /// </summary>
    /// <remarks>
    /// The frame leaves the pass out while they are not built, and still clears each target that the pass loads with
    /// <see cref="TargetLoad.Clear"/>.
    /// </remarks>
    public DrawShaders? DrawShaders { get; init; }

    internal RenderStage Stage { get; init; }

    // The images of image keys that the pass reads or writes. The render graph turns them into uses.
    internal ReadOnlyMemory<ImageUse> Images { get; init; }
}
