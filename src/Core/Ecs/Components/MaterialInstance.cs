using Magic.Media;

namespace Magic.Ecs.Components;

/// <summary>
/// The material of a slot: the <see cref="Material"/> asset it draws with, and the params this entity sets over those
/// of the asset.
/// </summary>
/// <remarks>
/// A <see cref="MaterialSet"/> or <see cref="MaterialSlots"/> holds one for each slot. It is plain data, saved with the
/// world when the component differs from that of its prefab. To change the slot of a renderer, put back a changed
/// copy: <c>slot = renderer.Materials[0]; slot.Overrides["color"] = new Color(1, 0, 0); renderer.Materials =
/// renderer.Materials.With(0, slot);</c>. In a file, it is the handle alone, <c>{ "id": 1234 }</c>, or
/// <c>{ "handle": { "id": 1234 }, "overrides": { "color": { "r": 1, "a": 1 } } }</c>.
/// </remarks>
public record struct MaterialInstance
{
    public AssetHandle<Material> Handle;

    public MaterialOverrides Overrides;

    internal readonly void AddHandles(ISet<ulong> ids)
    {
        Handle.AddTo(ids);
        Overrides.AddHandles(ids);
    }
}
