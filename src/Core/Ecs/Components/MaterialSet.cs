using System.Text.Json.Serialization;
using Magic.Files;
using Magic.Media;

namespace Magic.Ecs.Components;

/// <summary>
/// The materials of a <see cref="Renderer"/>: a <see cref="MaterialInstance"/> for each slot that a mesh of its model
/// names (<see cref="Mesh.MaterialSlot"/>).
/// </summary>
/// <remarks>
/// It holds only the number of a list in the <see cref="MaterialSets"/> of the run, so the component stays a few bytes
/// for any count of slots. The run holds equal lists one time, so equal lists are equal sets. In a file, it is an array
/// of instances by slot, as <see cref="MaterialSlots"/>.
/// </remarks>
[JsonConverter(typeof(JsonFormat.RunOnly<MaterialSet>))]
public readonly struct MaterialSet : IEquatable<MaterialSet>
{
    public const int Capacity = MaterialSlots.Capacity;

    internal MaterialSet(int id) => Id = id;

    public static MaterialSet None => default;

    /// <summary>
    /// The number of the list in the run, which a file never holds; 0 for <see cref="None"/>.
    /// </summary>
    internal int Id { get; }

    public static bool operator ==(MaterialSet left, MaterialSet right) => left.Equals(right);

    public static bool operator !=(MaterialSet left, MaterialSet right) => !left.Equals(right);

    /// <summary>
    /// Whether both hold the same material, setting the same params, in every slot.
    /// </summary>
    /// <remarks>
    /// Compare only the sets of one run.
    /// </remarks>
    public bool Equals(MaterialSet other) => Id == other.Id;

    public override bool Equals(object? obj) => obj is MaterialSet other && Equals(other);

    public override int GetHashCode() => Id;
}
