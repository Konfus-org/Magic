using System.Collections.Immutable;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Projects;

namespace Magic.Testing;

/// <summary>
/// The assets of a small scene for the tests of the commands: a prefab of two parts, and a domain that places it one
/// time.
/// </summary>
public static class Scene
{
    public const ulong TreeId = 1;

    public const ulong YardId = 2;

    /// <summary>
    /// The files of the tree and the yard, for the project of a run.
    /// </summary>
    public static ImmutableArray<TestAsset> Assets { get; } =
    [new("Tree.prefab", TreeId, nameof(Prefab)), new("Yard.domain", YardId, nameof(Domain))];

    /// <summary>
    /// A gem that gives the tree for each <c>.prefab</c> file and the yard for each <c>.domain</c> file.
    /// </summary>
    public static void Register(GemDescription gem) =>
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
                new Domain { Chunks = [new Chunk(0, 0, 0, new AssetHandle<Prefab>(TreeId))] }
            ));
}
