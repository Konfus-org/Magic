using System.Collections.Immutable;
using System.Linq;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Ecs;

/// <summary>
/// The component types that Core and the running gems declare, found by the name that a file gives.
/// </summary>
/// <remarks>
/// A published game cannot search its code, so Core and each gem name their components in their registration.
/// Registered on the game thread. Read on any thread.
/// </remarks>
public static class ComponentDefinitions
{
    private static readonly Named<ComponentDefinition> _named = new("component");

    // Core's own components are there from the start, as code with no run reads them.
    static ComponentDefinitions() => _ = Register("Core", Registration.Core.Given.Components);

    /// <summary>
    /// Each component type, in the order of the names.
    /// </summary>
    public static ImmutableArray<ComponentDefinition> All => _named.All;

    /// <summary>
    /// Finds the one component type named <paramref name="name"/>, or says why there is none.
    /// </summary>
    public static Result<ComponentDefinition> Find(string name) => _named.Find(name);

    /// <summary>
    /// Finds the declaration of the component struct <paramref name="type"/>, or null when nothing declares it.
    /// </summary>
    public static ComponentDefinition? Find(Type type) => _named.All.FirstOrDefault(one => one.Type == type);

    // Call it on the game thread, and dispose the subscription when the gem ends.
    internal static Subscription Register(string gem, IEnumerable<ComponentDefinition> added) =>
        _named.Register(gem, added.Select(one => (one.Name, one)));
}
