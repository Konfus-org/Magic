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

    /// <summary>
    /// Writes the files of the tree and the yard into the project of the run, and runs the frames in which the world
    /// takes them.
    /// </summary>
    public static void Write(TestRun run)
    {
        run.WriteAsset<Prefab>("Tree.prefab", TreeId, string.Empty);
        run.WriteAsset<Domain>("Yard.domain", YardId, string.Empty);
        run.TakeAssetChanges();
    }
}
