using Magic.Graphics.Shaders;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.Graphics.Gpu;

/// <summary>
/// A material on the GPU, as a mesh draws with it: the material shader's struct, where in the frame it draws, its
/// alpha mode and sides, whether it casts shadows, the byte offset of its row in the materials buffer, its flags, the
/// row of the failure table that it shows, or 0, and the number of its look.
/// </summary>
/// <remarks>
/// The look is 1 until a file that the material is made from changes in the run: the material's, its shader's or a
/// texture's. Each change gives it a number above each one before, also when the material was unloaded then. So a
/// picture that was kept of what it draws, such as an impostor, is seen to be old. A param that the game sets gives no
/// new look: a game sets one in each frame of an animation, and each kept picture would then be drawn again in each
/// frame.
/// </remarks>
internal readonly record struct GpuMaterial(
    ShaderTypeArgument Type,
    BatchPhase Phase,
    AlphaMode AlphaMode,
    bool IsDoubleSided,
    bool CastsShadows,
    uint Row,
    InstanceBits Flags,
    uint Failure,
    int Look
);
