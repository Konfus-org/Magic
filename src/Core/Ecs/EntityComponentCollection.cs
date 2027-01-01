using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Magic.Ecs;

/// <summary>
/// The components of one entity as values, outside the ECS: at most one of each type.
/// </summary>
/// <remarks>
/// The last of two components with one type counts. It lists the components in the order that they came.
/// </remarks>
public sealed class EntityComponentCollection : IReadOnlyCollection<IComponent>
{
    private readonly Dictionary<Type, IComponent> _byType = [];

    public EntityComponentCollection(IEnumerable<IComponent> components)
    {
        foreach (IComponent component in components)
        {
            _byType[component.GetType()] = component;
        }
    }

    public int Count => _byType.Count;

    /// <summary>
    /// The type of each component.
    /// </summary>
    public IEnumerable<Type> Types => _byType.Keys;

    /// <summary>
    /// Whether a component of <paramref name="type"/> is there.
    /// </summary>
    public bool Has(Type type) => _byType.ContainsKey(type);

    /// <summary>
    /// Gives the component of <paramref name="type"/>, and returns false when none is there.
    /// </summary>
    public bool TryGet(Type type, [MaybeNullWhen(false)] out IComponent component) =>
        _byType.TryGetValue(type, out component);

    public IEnumerator<IComponent> GetEnumerator() => _byType.Values.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
