using Magic.Graphics.Shaders;
using Magic.Media;

namespace Magic.Graphics.Worlds;

/// <summary>
/// One batch of a <see cref="GpuWorld"/>: its material shader and pipeline, and its part of the draws.
/// </summary>
/// <param name="Material">The material shader's struct, which the batch's entries are specialised with.</param>
/// <param name="Phase">Where in the frame it draws.</param>
/// <param name="AlphaMode">How its material's alpha mixes it with what is behind it, which picks its blend.</param>
/// <param name="IsDoubleSided">Whether its back faces draw too.</param>
/// <param name="CastsShadows">Whether it draws into the shadow maps.</param>
/// <param name="FirstDraw">The index of its first draw in each list of draws.</param>
/// <param name="MaxDraws">Its draws: its draw groups times <see cref="GpuWorld.MaxLevels"/>, one for each level of
/// detail of each mesh.</param>
public readonly record struct DrawBatch(
    ShaderTypeArgument Material,
    BatchPhase Phase,
    AlphaMode AlphaMode,
    bool IsDoubleSided,
    bool CastsShadows,
    int FirstDraw,
    int MaxDraws
);
