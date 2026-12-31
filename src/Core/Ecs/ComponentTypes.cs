using System.Collections.Immutable;
using System.Linq;
using Magic.Gem;
using Magic.Utils;

namespace Magic.Ecs;

/// <summary>
/// The component types that Core and the gems of the run declare, found by the name that a file gives.
/// </summary>
/// <remarks>
/// A published game cannot search its code, so Core and each gem name their components in their registration.
/// Each is kept while its gem runs. Registered on the game thread. Read on any thread.
/// </remarks>
public sealed class ComponentTypes
{
    private readonly TypeRegistry<ComponentType> _named = new("component type");

    /// <summary>
    /// Makes the table with Core's own components, which Core's registration gives. The run adds those of each gem
    /// with <see cref="Register"/>.
    /// </summary>
    internal ComponentTypes(IEnumerable<ComponentType> core) => _ = Register(Registration.CoreName, core);

    /// <summary>
    /// Each component type, in the order of the names.
    /// </summary>
    public ImmutableArray<ComponentType> All => _named.All;

    /// <summary>
    /// Finds the one component type named <paramref name="name"/>, or says why there is none.
    /// </summary>
    public Result<ComponentType> Find(string name) => _named.Find(name);

    /// <summary>
    /// Finds the component type of the struct <paramref name="type"/>, or says why there is none.
    /// </summary>
    public Result<ComponentType> Find(Type type) =>
        _named.All.FirstOrDefault(declared => declared.Type == type) is { } found
            ? Result.Success(found)
            : Result.Failure($"no gem that the project lists declares the component type {type.Name}.");

    /// <summary>
    /// Adds the component types that <paramref name="gem"/> declares, until the subscription is disposed when the gem
    /// ends.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread.
    /// </remarks>
    internal Subscription Register(string gem, IEnumerable<ComponentType> types) =>
        _named.Register(gem, types.Select(type => (type.Name, type)));
}
