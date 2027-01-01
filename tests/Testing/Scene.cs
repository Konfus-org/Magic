using System.Collections.Immutable;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Gem;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Worlds;

namespace Magic.Testing;

/// <summary>
/// A small scene for the tests of the commands: a prefab of two parts, a domain with the same two parts, a realm of that domain, and a
/// player.
/// </summary>
public static class Scene
{
    public const ulong TreeId = 1;

    public const ulong YardId = 2;

    /// <summary>
    /// The realm that holds only the yard.
    /// </summary>
    public const ulong YardRealmId = 20;

    /// <summary>
    /// The files of the tree, the yard and its realm, for the project of a run.
    /// </summary>
    public static ImmutableArray<TestAsset> Assets { get; } =
    [
        new("Tree.prefab", TreeId, nameof(Prefab)),
        new("Yard.domain", YardId, nameof(Domain)),
        new("Yard.realm", YardRealmId, nameof(Realm), """{ "domains": [ { "domain": { "id": 2 } } ] }"""),
    ];

    /// <summary>
    /// Puts an entity with the tag of the player and with <paramref name="component"/> in the world.
    /// </summary>
    public static Entity CreatePlayer(World world, IComponent component)
    {
        ArgumentNullException.ThrowIfNull(world);
        Tags tags = default;
        tags.Add(Tag.Player);

        return world.Entities.Create([component, tags]);
    }

    /// <summary>
    /// A gem that gives the tree for each <c>.prefab</c> file and the yard for each <c>.domain</c> file.
    /// </summary>
    public static void Register(GemRegistration gem) =>
        gem.Provides(static _ => new FixedImporter<Prefab>(
                ".prefab",
                new Prefab
                {
                    Parts =
                    [
                        new PrefabPart { Name = "Trunk", Components = [new Transform()] },
                        new PrefabPart { Name = "Crown", Components = [new Transform()] },
                    ],
                }
            ))
            .Provides(static _ => new FixedImporter<Domain>(
                ".domain",
                new Domain
                {
                    Parts =
                    [
                        new PrefabPart { Name = "Trunk", Components = [new Transform()] },
                        new PrefabPart { Name = "Crown", Components = [new Transform()] },
                    ],
                }
            ));
}
