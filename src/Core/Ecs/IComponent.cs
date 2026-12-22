using System.Text.Json.Serialization;
using Magic.Media;

namespace Magic.Ecs;

/// <summary>
/// Marks a struct as a component: plain unmanaged data in public fields, which an entity holds in the
/// <see cref="IEcs"/>.
/// </summary>
/// <remarks>
/// Other members give values that follow from the fields. Make a component with <c>new</c>, which gives the fields
/// their defaults. Do not use <c>default</c>, which sets every field to zero.
/// </remarks>
[JsonConverter(typeof(ComponentJsonConverter))]
public interface IComponent
{
    /// <summary>
    /// Adds the id of each <see cref="AssetHandle{T}"/> that it holds, at any depth, to <paramref name="ids"/>: for the
    /// <see cref="IAsset{TSelf}.AddHandles"/> of a prefab that holds it.
    /// </summary>
    /// <remarks>
    /// A component that holds a handle adds it, so that a change of the asset that it names reaches the prefab.
    /// </remarks>
    void AddHandles(ISet<ulong> ids) { }
}
