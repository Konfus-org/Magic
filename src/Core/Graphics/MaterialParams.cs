using System.Diagnostics.CodeAnalysis;
using Magic.Ecs.Components;
using Magic.Media;

namespace Magic.Graphics;

/// <summary>
/// Gets whether the texture that <paramref name="param"/> samples is on the GPU, and its heap ids and its sampler's
/// when it is; the first ask starts reading it.
/// </summary>
public delegate GpuState TextureLookup(MaterialParam param, out uint texture, out uint sampler);

/// <summary>
/// The params of a slot over those of its material, with their textures got through <paramref name="Textures"/>.
/// </summary>
public readonly record struct MaterialParams(Material Material, MaterialOverrides Overrides, TextureLookup Textures)
{
    /// <summary>
    /// Gets the param that sets the field <paramref name="name"/>: the slot's, else the material's; false when none sets
    /// it.
    /// </summary>
    public bool TryGetParam(string name, [MaybeNullWhen(false)] out MaterialParam param) =>
        Overrides.TryGet(name, out param) || Material.Params.TryGetValue(name, out param);
}
