using Magic.Graphics.Shaders;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.Graphics.Resources;

/// <summary>
/// A material on the GPU, as a mesh draws with it: the material shader's struct, where in the frame it draws, its
/// alpha mode and sides, whether it casts shadows, the byte offset of its row in the materials buffer, its flags, and
/// the row of the failure table that it shows, or 0.
/// </summary>
internal readonly record struct GpuMaterial(
    ShaderTypeArgument Type,
    BatchPhase Phase,
    AlphaMode AlphaMode,
    bool IsDoubleSided,
    bool CastsShadows,
    uint Row,
    InstanceBits Flags,
    uint Failure
);
