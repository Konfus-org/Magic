using Magic.Resources.Components;

namespace Magic.Ecs.Components;

/// <summary>
/// The values that a prefab gives one script of an entity, or the state that a save kept of a copy of it.
/// </summary>
/// <remarks>
/// It holds only the number of the values in the <see cref="ScriptValueSets"/> of the run, so a
/// <see cref="ScriptSlot"/> stays plain unmanaged data.
/// </remarks>
public readonly struct ScriptValues : IEquatable<ScriptValues>
{
    internal ScriptValues(int id) => Id = id;

    public static ScriptValues None => default;

    /// <summary>
    /// The number of the values in the run, which a file never holds; 0 for none.
    /// </summary>
    internal int Id { get; }

    public static bool operator ==(ScriptValues left, ScriptValues right) => left.Equals(right);

    public static bool operator !=(ScriptValues left, ScriptValues right) => !left.Equals(right);

    /// <summary>
    /// Whether both are the same set of values: the files of equal values give one set, and each set that a save kept
    /// is its own.
    /// </summary>
    /// <remarks>
    /// Compare only the values of one run.
    /// </remarks>
    public bool Equals(ScriptValues other) => Id == other.Id;

    public override bool Equals(object? obj) => obj is ScriptValues other && Equals(other);

    public override int GetHashCode() => Id;
}
