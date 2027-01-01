using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Gem;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Worlds;

/// <summary>
/// The world: how it loads and unloads a domain, spawns a prefab, starts, follows a changed file and flushes.
/// </summary>
/// <remarks>
/// Each part of a domain becomes an entity, at the position where the domain loads. A flush frees the script state
/// that no entity holds.
/// </remarks>
public sealed class WorldTests
{
    private const ulong FieldId = 3;

    private const ulong BushId = 4;

    // The realm that holds only the field.
    private const ulong FieldRealmId = 5;

    private const ulong ScriptId = 9;

    [Fact]
    public void LoadMakesAnEntityForEachPartOfTheDomain()
    {
        using TestRun run = CreateSceneRun();

        Load(run, Scene.YardId, Vector3.Zero);

        Assert.Equal(2, run.GetEntities().Length);
    }

    [Fact]
    public void LoadListsTheDomain()
    {
        using TestRun run = CreateSceneRun();

        LoadedDomain yard = Load(run, Scene.YardId, Vector3.Zero);

        Assert.Equal([yard], run.Get<World>().Domains);
    }

    [Fact]
    public void LoadPutsTheEntitiesAtThePositionOfTheDomain()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "7", field: string.Empty);

        Load(run, Scene.YardId, new Vector3(0, 20, 0));

        Assert.Equal([27], GetHeights(run));
    }

    [Fact]
    public void OneDomainLoadsMoreThanOneTime()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "7", field: string.Empty);

        Load(run, Scene.YardId, Vector3.Zero);
        Load(run, Scene.YardId, new Vector3(0, 20, 0));

        Assert.Equal([7, 27], GetHeights(run));
    }

    [Fact]
    public void UnloadDestroysTheEntitiesOfTheDomainOnly()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "7", field: "9");
        LoadedDomain yard = Load(run, Scene.YardId, Vector3.Zero);
        Load(run, FieldId, Vector3.Zero);

        run.Get<World>().Unload(yard);

        Assert.Equal([9], GetHeights(run));
    }

    [Fact]
    public void OpenTakesThePlaceOfTheLoadedDomain()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "7", field: "9");
        Load(run, Scene.YardId, Vector3.Zero);

        Open(run, FieldRealmId);

        Assert.Equal(
            [new AssetHandle<Domain>(FieldId)],
            run.Get<World>().Domains.Select(static domain => domain.Asset)
        );
    }

    [Fact]
    public void OpenOfAMissingRealmLeavesTheWorld()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "7", field: string.Empty);
        LoadedDomain yard = Load(run, Scene.YardId, Vector3.Zero);

        Open(run, 99);

        Assert.Equal([yard], run.Get<World>().Domains);
    }

    [Fact]
    public void EachEntityOfALoadedDomainHasAPlacedPart()
    {
        using TestRun run = CreateSceneRun();
        LoadedDomain yard = Load(run, Scene.YardId, Vector3.Zero);

        Dictionary<Entity, PlacedPart> placed = run.Get<World>().GetPlaced();

        Assert.Equal(["Trunk", "Crown"], yard.Entities.Select(entity => placed[entity].Part.Name));
    }

    [Fact]
    public void AGlobalEntityOutlivesTheDomainThatMadeIt()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "global 7", field: string.Empty);
        LoadedDomain yard = Load(run, Scene.YardId, Vector3.Zero);

        run.Get<World>().Unload(yard);

        Assert.Equal([7], GetHeights(run));
    }

    [Fact]
    public void AnEntityThatTheGameMadeOutlivesEachUnload()
    {
        using TestRun run = CreateSceneRun();
        Load(run, Scene.YardId, Vector3.Zero);
        Entity made = run.Get<World>().Entities.Create([new Transform()]);

        run.Get<World>().UnloadAll();

        Assert.Equal([made], run.GetEntities());
    }

    [Fact]
    public void SaveGivesAFailureWhenNoGemKeepsTheWorld()
    {
        using TestRun run = CreateSceneRun();
        Load(run, Scene.YardId, Vector3.Zero);

        Result<byte[]> saved = run.Get<World>().Save();

        Assert.False(saved.Ok);
    }

    [Fact]
    public void AGemPutsItsStateInTheEntitiesBeforeASave()
    {
        Kept kept = new();
        using TestRun run = CreateSceneRun(
            gem => gem.Provides<IWorldPersistence>(_ => kept),
            static gem => gem.Provides(static services => new Planter(services.Get<World>()))
        );

        run.SaveWorld();

        Assert.Equal(1, kept.EntitiesAtSave);
    }

    [Fact]
    public void AFlushFreesTheScriptStateThatNoEntityHolds()
    {
        using TestRun run = CreateSceneRun();
        ScriptValues state = run.Get<World>().ScriptValueSets.Add([CreateValue("health", "3")]);

        run.Get<World>().Flush();

        Assert.Empty(run.Get<World>().ScriptValueSets.Get(state));
    }

    [Fact]
    public void AFlushKeepsTheScriptStateThatAnEntityHolds()
    {
        using TestRun run = CreateSceneRun();
        AssetHandle<Script> script = new(ScriptId);
        ScriptContainer scripts = default;
        scripts.Add(script);
        scripts.Keep(script, run.Get<World>().ScriptValueSets.Add([CreateValue("health", "4")]));
        ScriptValues state = scripts[0].Values;
        run.Get<World>().Entities.Create([scripts]);

        run.Get<World>().Flush();

        Assert.Single(run.Get<World>().ScriptValueSets.Get(state));
    }

    [Fact]
    public void ATimeScaleBelowZeroIsZero()
    {
        using TestRun run = CreateSceneRun();
        World world = run.Get<World>();

        world.TimeScale = -2;

        Assert.Equal(0, world.TimeScale);
    }

    [Fact]
    public void SpawnOfAMissingPrefabMakesNoEntity()
    {
        using TestRun run = CreateSceneRun();

        Finish(
            run,
            run.Get<World>().SpawnAsync(new AssetHandle<Prefab>(99), new Transform(), null, CancellationToken.None)
        );

        Assert.Empty(run.GetEntities());
    }

    [Fact]
    public void SpawnPutsThePrefabUnderTheTransform()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: string.Empty, field: string.Empty);

        Finish(
            run,
            run.Get<World>()
                .SpawnAsync(
                    new AssetHandle<Prefab>(BushId),
                    new Transform { Position = new Vector3(0, 20, 0) },
                    null,
                    CancellationToken.None
                )
        );

        Assert.Equal([27], GetHeights(run));
    }

    [Fact]
    public void ASpawnedEntityOutlivesEachUnload()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "9", field: string.Empty);
        Load(run, Scene.YardId, Vector3.Zero);
        Finish(
            run,
            run.Get<World>().SpawnAsync(new AssetHandle<Prefab>(BushId), new Transform(), null, CancellationToken.None)
        );

        run.Get<World>().UnloadAll();

        Assert.Equal([7], GetHeights(run));
    }

    [Fact]
    public void StartOpensTheEntryPointOfTheProject()
    {
        using TestRun run = CreateTextRun(
            new TestProject { EntryPoint = new AssetHandle<Realm>(FieldRealmId) },
            yard: string.Empty,
            field: "7"
        );

        run.StartWorld();

        Assert.Equal(
            [new AssetHandle<Domain>(FieldId)],
            run.Get<World>().Domains.Select(static domain => domain.Asset)
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(99)]
    public void StartOpensTheDefaultRealmWhenTheEntryPointDoesNotOpen(ulong entryPoint)
    {
        using TestRun run = CreateTextRun(
            new TestProject
            {
                EntryPoint = new AssetHandle<Realm>(entryPoint),
                BuiltIn =
                [
                    new TestAsset("Domains/Default.domain", 50, nameof(Domain)),
                    new TestAsset("Realms/Default.realm", 51, nameof(Realm), CreateRealm(50)),
                ],
            },
            yard: string.Empty,
            field: string.Empty
        );

        run.StartWorld();

        Assert.Equal([new AssetHandle<Domain>(50)], run.Get<World>().Domains.Select(static domain => domain.Asset));
    }

    [Fact]
    public void AChangeOfTheDomainFileMakesItsEntitiesAgain()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "7", field: string.Empty);
        Load(run, Scene.YardId, Vector3.Zero);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Yard.domain", "7 0");
        run.UpdateUntil(() => run.GetEntities().Length == 2);

        Assert.Equal([0, 7], GetHeights(run));
    }

    [Fact]
    public void AChangeOfTheDomainFileLosesWhatTheGameChanged()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "7", field: string.Empty);
        LoadedDomain yard = Load(run, Scene.YardId, Vector3.Zero);
        run.Get<World>().Entities.Set(yard.Entities[0], new Transform { Position = new Vector3(0, 50, 0) });
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Yard.domain", "7 0");
        run.UpdateUntil(() => run.GetEntities().Length == 2);

        Assert.Equal([0, 7], GetHeights(run));
    }

    [Fact]
    public void ADomainFileThatDoesNotReadLeavesTheLoadedWorld()
    {
        using TestRun run = CreateTextRun(new TestProject(), yard: "7", field: string.Empty);
        Load(run, Scene.YardId, Vector3.Zero);
        using Subscription watch = WatchAssets(run);

        run.Files.WriteText("Tests/Yard.domain", "no domain");
        int frames = 0;
        run.UpdateUntil(() => frames++ == 3);

        Assert.Equal([7], GetHeights(run));
    }

    private static KeyValuePair<string, JsonElement> CreateValue(string name, string json) =>
        KeyValuePair.Create(name, JsonElement.Parse(json));

    // A run with the ECS, whose project holds the files of the scene.
    private static TestRun CreateSceneRun(params ReadOnlySpan<Action<GemRegistration>> gems) =>
        new(Scene.Assets, [FakeEcs.Register, Scene.Register, .. gems]);

    // A run whose files are texts. A file holds the height of each of its parts: the bush is one part at 7. The word
    // global before the heights gives each part the tag of a global. A text that starts with the word no fails.
    private static TestRun CreateTextRun(TestProject project, string yard, string field) =>
        new(
            project with
            {
                Assets =
                [
                    new TestAsset("Yard.domain", Scene.YardId, nameof(Domain), yard),
                    new TestAsset("Field.domain", FieldId, nameof(Domain), field),
                    new TestAsset("Bush.prefab", BushId, nameof(Prefab), "7"),
                    new TestAsset("Field.realm", FieldRealmId, nameof(Realm), CreateRealm(FieldId)),
                ],
            },
            [
                FakeEcs.Register,
                static gem =>
                    gem.Provides(static _ => new TextImporter<Prefab>(
                            ".prefab",
                            static text =>
                                ReadParts(text) is { Ok: true, Value: { } parts }
                                    ? Result.Success(new Prefab { Parts = parts })
                                    : Result.Failure("a word is no height.")
                        ))
                        .Provides(static _ => new TextImporter<Domain>(
                            ".domain",
                            static text =>
                                ReadParts(text) is { Ok: true, Value: { } parts }
                                    ? Result.Success(new Domain { Parts = parts })
                                    : Result.Failure("a word is no height.")
                        )),
            ]
        );

    private static Result<ImmutableArray<PrefabPart>> ReadParts(string text)
    {
        if (text.StartsWith("no", StringComparison.Ordinal))
            return Result.Failure("a word is no height.");

        Tags tags = default;
        tags.Add(text.StartsWith("global", StringComparison.Ordinal) ? Tag.Global : Tag.Static);

        return Result.Success<ImmutableArray<PrefabPart>>([
            .. text.Replace("global", string.Empty, StringComparison.Ordinal)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(height => new PrefabPart
                {
                    Components =
                    [
                        tags,
                        new Transform
                        {
                            Position = new Vector3(0, float.Parse(height, CultureInfo.InvariantCulture), 0),
                        },
                    ],
                }),
        ]);
    }

    // Tells the assets of each file of the project that changes, as a gem that watches the files does.
    private static Subscription WatchAssets(TestRun run)
    {
        Assets assets = run.Get<Assets>();

        return run.Files.Watch(TestRun.ProjectFolder, file => assets.Reload([file])).Value;
    }

    // The height of each entity of the world, from the lowest.
    private static ImmutableArray<float> GetHeights(TestRun run) =>
        [.. run.GetEntities().Select(entity => run.Get<World>().Entities.Get<Transform>(entity).Position.Y).Order()];

    // Loads the domain at the position, and runs the frames of the world until it is there.
    private static LoadedDomain Load(TestRun run, ulong domain, Vector3 position) =>
        Finish(run, run.Get<World>().LoadAsync(new AssetHandle<Domain>(domain), position, null, CancellationToken.None))
            is { Ok: true, Value: { } loaded }
            ? loaded
            : throw new InvalidOperationException("The domain did not load.");

    private static void Open(TestRun run, ulong realm) =>
        Finish(run, run.Get<World>().OpenAsync(new AssetHandle<Realm>(realm), null, CancellationToken.None));

    // The file of a realm that holds only the domain.
    private static string CreateRealm(ulong domain) => $$"""{ "domains": [ { "domain": { "id": {{domain}} } } ] }""";

    // Runs the frames of the world until the task ends, and gives its result.
    private static T Finish<T>(TestRun run, Task<T> task)
    {
        run.UpdateUntil(() => task.IsCompleted);

        return run.Wait(task);
    }

    // Keeps no bytes, and counts the entities that the world has when it saves.
    private sealed class Kept : IWorldPersistence
    {
        public int EntitiesAtSave { get; private set; }

        public Result<byte[]> Save(World world)
        {
            foreach (EcsChunk chunk in world.Entities.Query())
            {
                EntitiesAtSave += chunk.Entities.Length;
            }

            return Result.Success(Array.Empty<byte>());
        }

        public Task<Result> RestoreAsync(
            World world,
            byte[] bytes,
            IProgress<LoadProgress>? progress,
            CancellationToken cancel
        ) => Task.FromResult(Result.Success());
    }

    private sealed class Planter(World world) : IHookIntoWorldSave
    {
        public void OnWorldSaving() => world.Entities.Create([new Camera()]);
    }
}
