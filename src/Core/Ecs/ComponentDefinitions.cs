using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Linq;
using Magic.Files;
using Magic.Utils;

namespace Magic.Ecs;

/// <summary>
/// The component types that Core and the running gems declare, found by the name that a file gives.
/// </summary>
/// <remarks>
/// A published game cannot search its code, so Core lists its own components here and each gem names its own in its
/// registration. Registered on the game thread. Read on any thread.
/// </remarks>
public static class ComponentDefinitions
{
    private static readonly ImmutableArray<ComponentDefinition> _core =
    [
        ComponentDefinition.Create(CoreJson.Default.Ambiance),
        ComponentDefinition.Create(CoreJson.Default.Camera),
        ComponentDefinition.Create(CoreJson.Default.Contacts),
        ComponentDefinition.Create(CoreJson.Default.DirectionalLight),
        ComponentDefinition.Create(CoreJson.Default.Owner),
        ComponentDefinition.Create(CoreJson.Default.Physics),
        ComponentDefinition.Create(CoreJson.Default.PointLight),
        ComponentDefinition.Create(CoreJson.Default.PostProcessing),
        ComponentDefinition.Create(CoreJson.Default.RectLight),
        ComponentDefinition.Create(CoreJson.Default.Reflection),
        ComponentDefinition.Create(CoreJson.Default.Renderer),
        ComponentDefinition.Create(CoreJson.Default.ScriptContainer),
        ComponentDefinition.Create(CoreJson.Default.Sky),
        ComponentDefinition.Create(CoreJson.Default.Sound),
        ComponentDefinition.Create(CoreJson.Default.SpotLight),
        ComponentDefinition.Create(CoreJson.Default.Tags),
        ComponentDefinition.Create(CoreJson.Default.Transform),
        ComponentDefinition.Create(CoreJson.Default.Volume),
    ];

    // Replaced whole on the game thread, and read whole on any thread.
    private static Index _index = Index.Create(_core);

    /// <summary>
    /// Each component type, in the order of the names.
    /// </summary>
    public static ImmutableArray<ComponentDefinition> All => Volatile.Read(ref _index).All;

    /// <summary>
    /// Finds the one component type named <paramref name="name"/>, or says why there is none.
    /// </summary>
    public static Result<ComponentDefinition> Find(string name)
    {
        ImmutableArray<ComponentDefinition> named = Volatile.Read(ref _index).ByName.GetValueOrDefault(name, []);

        return named.Length switch
        {
            1 => Result.Success(named[0]),
            0 => Result.Failure($"no gem that runs declares a component named {name}."),
            _ => Result.Failure(
                $"more than one component is named {name}: {string.Join(", ", named.Select(one => one.Type.FullName))}."
            ),
        };
    }

    /// <summary>
    /// Finds the declaration of the component struct <paramref name="type"/>, or null when nothing declares it.
    /// </summary>
    public static ComponentDefinition? Find(Type type) => Volatile.Read(ref _index).ByType.GetValueOrDefault(type);

    // Call it on the game thread, and dispose the subscription when the gem ends.
    internal static Subscription Register(ImmutableArray<ComponentDefinition> added)
    {
        if (added.IsEmpty)
            return new Subscription(static () => { });

        Volatile.Write(ref _index, Index.Create([.. _index.All, .. added]));

        return new Subscription(() => Volatile.Write(ref _index, Index.Create([.. _index.All.Except(added)])));
    }

    private sealed record Index(
        ImmutableArray<ComponentDefinition> All,
        FrozenDictionary<string, ImmutableArray<ComponentDefinition>> ByName,
        FrozenDictionary<Type, ComponentDefinition> ByType
    )
    {
        public static Index Create(ImmutableArray<ComponentDefinition> all) =>
            new(
                [.. all.OrderBy(one => one.Name, StringComparer.Ordinal)],
                all.GroupBy(one => one.Name, StringComparer.Ordinal)
                    .ToFrozenDictionary(group => group.Key, group => group.ToImmutableArray(), StringComparer.Ordinal),
                all.DistinctBy(one => one.Type).ToFrozenDictionary(one => one.Type)
            );
    }
}
