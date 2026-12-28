using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.DeferredRendering;

/// <summary>
/// The shaders that draw only the depth of a batch, as a map of a light or a view from above does: the pixel stages
/// of <c>DeferredRendering/Depth</c> behind the vertex stage that the caller gives.
/// </summary>
/// <remarks>
/// Only a masked batch evaluates its material, to cut out its holes. The others share one pixel stage that does
/// nothing. Render thread.
/// </remarks>
public sealed class DepthShaders(Assets assets, ShaderEntry vertex)
{
    private readonly ShaderEntry _pixel = ShaderEntry.Create(
        assets,
        "DeferredRendering/Depth",
        "DrawDepthPixel",
        ShaderStage.Pixel
    );

    private readonly ShaderEntry _maskedPixel = ShaderEntry.Create(
        assets,
        "DeferredRendering/Depth",
        "DrawMaskedDepthPixel",
        ShaderStage.Pixel
    );

    private readonly Dictionary<(ShaderTypeArgument, CullMode, bool), DrawShaders> _shaders = [];

    /// <summary>
    /// The shaders of the depth draws of <paramref name="batch"/>, which test and write the depth, with
    /// <paramref name="cull"/> and <paramref name="isDepthClamped"/> (<see cref="DrawShaders.HasDepthClamp"/>).
    /// </summary>
    public DrawShaders Get(in DrawBatch batch, CullMode cull, bool isDepthClamped)
    {
        bool isMasked = batch.Phase == BatchPhase.Masked;
        (ShaderTypeArgument, CullMode, bool) key = (isMasked ? batch.Material : default, cull, isDepthClamped);
        if (_shaders.TryGetValue(key, out DrawShaders shaders))
            return shaders;

        shaders = new DrawShaders(vertex, isMasked ? _maskedPixel with { TypeArguments = [batch.Material] } : _pixel)
        {
            Depth = DepthMode.TestAndWrite,
            Cull = cull,
            HasDepthClamp = isDepthClamped,
        };
        _shaders[key] = shaders;

        return shaders;
    }
}
