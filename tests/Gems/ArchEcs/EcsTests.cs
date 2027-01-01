using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Resources.Components;
using Magic.Testing;
using Xunit;

namespace Magic.ArchEcs.Tests;

/// <summary>
/// The ECS of the gem holds the entities and their components, and gives them out in chunks.
/// </summary>
public sealed class EcsTests
{
    [Fact]
    public void CreateMakesAnEntityThatIsAlive()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();

        Entity entity = ecs.Create([new Transform()]);

        Assert.True(ecs.IsAlive(entity));
    }

    [Fact]
    public void CreateManyMakesOneEntityForEachSetOfComponents()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity[] created = new Entity[3];

        ecs.CreateMany(
            [
                [new Transform()],
                [new Transform(), new Tags()],
                [new Tags()],
            ],
            created
        );

        Assert.Equal(3, created.Where(ecs.IsAlive).Distinct().Count());
    }

    [Fact]
    public void CreateManyGivesEachEntityItsOwnComponents()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity[] created = new Entity[2];

        ecs.CreateMany(
            [
                [CreateTransform(1)],
                [CreateTransform(2)],
            ],
            created
        );

        Assert.Equal([1, 2], created.Select(entity => ecs.Get<Transform>(entity).Position.X));
    }

    [Fact]
    public void DestroyEndsTheEntity()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([new Transform()]);

        ecs.Destroy(entity);

        Assert.False(ecs.IsAlive(entity));
    }

    [Fact]
    public void DestroyManyEndsEachEntity()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity[] entities = [ecs.Create([new Transform()]), ecs.Create([new Tags()])];

        ecs.DestroyMany(entities);

        Assert.All(entities, entity => Assert.False(ecs.IsAlive(entity)));
    }

    [Fact]
    public void DestroyManyLeavesTheOtherEntities()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity leaving = ecs.Create([new Transform()]);
        Entity staying = ecs.Create([new Transform()]);

        ecs.DestroyMany([leaving]);

        Assert.True(ecs.IsAlive(staying));
    }

    [Fact]
    public void GetGivesTheComponentThatTheEntityWasMadeWith()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(3)]);

        Transform transform = ecs.Get<Transform>(entity);

        Assert.Equal(3, transform.Position.X);
    }

    [Fact]
    public void SetAddsAComponentThatTheEntityDoesNotHave()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([new Tags()]);

        ecs.Set(entity, CreateTransform(4));

        Assert.Equal(4, ecs.Get<Transform>(entity).Position.X);
    }

    [Fact]
    public void SetReplacesAComponentThatTheEntityHas()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(1)]);

        ecs.Set(entity, CreateTransform(5));

        Assert.Equal(5, ecs.Get<Transform>(entity).Position.X);
    }

    [Fact]
    public void SetOfManyAddsAComponentThatTheEntityDoesNotHave()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(1)]);

        ecs.Set(entity, [CreateTransform(6), new Tags()]);

        Assert.True(ecs.Has<Tags>(entity));
    }

    [Fact]
    public void SetOfManyReplacesAComponentThatTheEntityHas()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(1)]);

        ecs.Set(entity, [CreateTransform(6), new Tags()]);

        Assert.Equal(6, ecs.Get<Transform>(entity).Position.X);
    }

    [Fact]
    public void MutateChangesTheComponentOfTheEntity()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(1)]);

        ecs.Mutate<Transform>(entity).Position = new Vector3(7, 0, 0);

        Assert.Equal(7, ecs.Get<Transform>(entity).Position.X);
    }

    [Fact]
    public void RemoveTakesTheComponentAway()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([new Transform(), new Tags()]);

        ecs.Remove<Tags>(entity);

        Assert.False(ecs.Has<Tags>(entity));
    }

    [Fact]
    public void RemoveLeavesTheOtherComponents()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(8), new Tags()]);

        ecs.Remove<Tags>(entity);

        Assert.Equal(8, ecs.Get<Transform>(entity).Position.X);
    }

    [Fact]
    public void GetComponentsGivesEachComponentOfTheEntity()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(8), CreateTags(Tag.Player)]);

        IComponent[] components = ecs.GetComponents(entity);

        Assert.Equivalent(new IComponent[] { CreateTransform(8), CreateTags(Tag.Player) }, components, strict: true);
    }

    [Fact]
    public void AQueryWithNoComponentGivesEachEntity()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity[] created = [ecs.Create([new Transform()]), ecs.Create([new Tags()])];

        List<Entity> found = Collect(ecs.Query());

        Assert.Equivalent(created, found, strict: true);
    }

    [Fact]
    public void AQueryOfOneComponentGivesOnlyTheEntitiesThatHaveIt()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity moved = ecs.Create([new Transform()]);
        ecs.Create([new Tags()]);

        List<Entity> found = Collect(ecs.Query<Transform>());

        Assert.Equal([moved], found);
    }

    [Fact]
    public void AQueryOfTwoComponentsGivesOnlyTheEntitiesThatHaveBoth()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        ecs.Create([new Transform()]);
        Entity both = ecs.Create([new Transform(), new Tags()]);

        List<Entity> found = Collect(ecs.Query<Transform, Tags>());

        Assert.Equal([both], found);
    }

    [Fact]
    public void AChunkGivesTheComponentOfEachEntityAtTheIndexOfTheEntity()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity[] created = new Entity[3];
        ecs.CreateMany(
            [
                [CreateTransform(1)],
                [CreateTransform(2)],
                [CreateTransform(3)],
            ],
            created
        );

        Dictionary<Entity, float> found = CollectPositions(ecs.Query<Transform>());

        Assert.Equal([1, 2, 3], created.Select(entity => found[entity]));
    }

    [Fact]
    public void AMutationWritesTheComponentsOfItsChunks()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(1)]);

        Place(ecs.Mutate<Transform>(), 9);

        Assert.Equal(9, ecs.Get<Transform>(entity).Position.X);
    }

    [Fact]
    public void AMutationOfTwoComponentsWritesBoth()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(1), new Tags()]);

        PlaceAndTag(ecs.Mutate<Transform, Tags>(), 9, Tag.Player);

        Assert.Equal((9, CreateTags(Tag.Player)), (ecs.Get<Transform>(entity).Position.X, ecs.Get<Tags>(entity)));
    }

    [Fact]
    public void AChunkThatASetWroteAfterAQueryIsAboveTheVersionOfTheQuery()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(1)]);
        long seen = ecs.Query<Transform>().Version;

        ecs.Set(entity, CreateTransform(2));

        Assert.True(GetWritten(ecs) > seen);
    }

    [Fact]
    public void AChunkThatNothingWroteAfterAQueryIsNotAboveTheVersionOfTheQuery()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        ecs.Create([CreateTransform(1)]);

        long seen = ecs.Query<Transform>().Version;

        Assert.False(GetWritten(ecs) > seen);
    }

    [Fact]
    public void AMutationMarksItsChunksWritten()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        ecs.Create([CreateTransform(1)]);
        long seen = ecs.Query<Transform>().Version;

        Place(ecs.Mutate<Transform>(), 1);

        Assert.True(GetWritten(ecs) > seen);
    }

    [Fact]
    public void ADestroyMarksTheChunkOfTheEntityWritten()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity leaving = ecs.Create([CreateTransform(1)]);
        ecs.Create([CreateTransform(2)]);
        long seen = ecs.Query<Transform>().Version;

        ecs.Destroy(leaving);

        Assert.True(GetWritten(ecs) > seen);
    }

    // Arch keeps some hundreds of transforms in a chunk, so the entities fill several.
    [Fact]
    public void AParallelMutationWritesEachEntityOfEachChunk()
    {
        const int Count = 5000;
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity[] created = new Entity[Count];
        ImmutableArray<IComponent>[] entities =
        [
            .. Enumerable.Repeat<ImmutableArray<IComponent>>([CreateTransform(1)], Count),
        ];
        ecs.CreateMany(entities, created);

        ecs.MutateParallel<float, Transform>(
            10,
            static (in x, chunk) =>
            {
                foreach (ref Transform transform in chunk.First)
                {
                    transform.Position += new Vector3(x, 0, 0);
                }
            }
        );

        Assert.All(created, entity => Assert.Equal(11, ecs.Get<Transform>(entity).Position.X));
    }

    [Fact]
    public void AParallelMutationCannotStartInAnOpenLoop()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        ecs.Create([new Transform()]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            RunInLoop(ecs, () => ecs.MutateParallel<int, Transform>(0, static (in _, _) => { }))
        );

        Assert.Contains("loop", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEntityCannotBeCreatedInAnOpenLoop()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        ecs.Create([new Transform()]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            RunInLoop(ecs, () => ecs.Create([new Transform()]))
        );

        Assert.Contains("loop", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEntityCannotBeDestroyedInAnOpenLoop()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([new Transform()]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            RunInLoop(ecs, () => ecs.Destroy(entity))
        );

        Assert.Contains("loop", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AComponentCannotBeAddedInAnOpenLoop()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([new Transform()]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            RunInLoop(ecs, () => ecs.Set(entity, new Tags()))
        );

        Assert.Contains("loop", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AComponentCannotBeRemovedInAnOpenLoop()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([new Transform(), new Tags()]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            RunInLoop(ecs, () => ecs.Remove<Tags>(entity))
        );

        Assert.Contains("loop", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AComponentThatTheEntityHasCanBeSetInAnOpenLoop()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(1)]);

        RunInLoop(ecs, () => ecs.Set(entity, CreateTransform(5)));

        Assert.Equal(5, ecs.Get<Transform>(entity).Position.X);
    }

    [Fact]
    public void ALoopThatEndsEarlyLetsTheEntitiesChangeAgain()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([new Transform()]);
        LeaveLoop(ecs);

        ecs.Destroy(entity);

        Assert.False(ecs.IsAlive(entity));
    }

    [Fact]
    public void ALoopInALoopOverTheSameQueryGetsEachEntityEachTime()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        ecs.Create([CreateTransform(1)]);
        ecs.Create([CreateTransform(2), new Tags()]);

        List<(float Outer, float Inner)> pairs = CollectPairs(ecs);

        Assert.Equal([(1, 1), (1, 2), (2, 1), (2, 2)], pairs.Order());
    }

    [Theory]
    [InlineData(nameof(IEcs.Get))]
    [InlineData(nameof(IEcs.Set))]
    [InlineData(nameof(IEcs.Mutate))]
    [InlineData(nameof(IEcs.Remove))]
    [InlineData(nameof(IEcs.GetComponents))]
    [InlineData(nameof(IEcs.Destroy))]
    public void ACallForADeadEntityThrows(string method)
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity dead = ecs.Create([new Transform()]);
        ecs.Destroy(dead);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Call(ecs, method, dead));

        Assert.Contains("not alive", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GetOfAComponentThatTheEntityDoesNotHaveThrows()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([new Tags()]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            _ = ecs.Get<Transform>(entity)
        );

        Assert.Contains(nameof(Transform), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RemoveOfAComponentThatTheEntityDoesNotHaveLeavesTheEntity()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(8)]);

        ecs.Remove<Tags>(entity);

        Assert.Equal([CreateTransform(8)], ecs.GetComponents(entity));
    }

    [Fact]
    public void DestroyManySkipsAnEntityThatIsDead()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity dead = ecs.Create([new Transform()]);
        Entity alive = ecs.Create([new Transform()]);
        ecs.Destroy(dead);

        ecs.DestroyMany([dead, alive]);

        Assert.False(ecs.IsAlive(alive));
    }

    [Fact]
    public void CreateManyRefusesASlotCountThatIsNotTheEntityCount()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();

        Assert.Throws<ArgumentException>(
            "created",
            () =>
                ecs.CreateMany(
                    [
                        [new Transform()],
                    ],
                    new Entity[2]
                )
        );
    }

    [Fact]
    public void AComponentThatNoGemDeclaresIsRefusedByItsName()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            ecs.Create([new Undeclared()])
        );

        Assert.Contains(nameof(Undeclared), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACallFromAnotherThreadThrows()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([new Transform()]);

        Exception? error = run.Wait(Task.Run(() => Record.Exception(() => ecs.IsAlive(entity))));

        Assert.IsType<InvalidOperationException>(error);
    }

    private static Transform CreateTransform(float x) => new() { Position = new Vector3(x, 0, 0) };

    private static Tags CreateTags(Tag tag)
    {
        Tags tags = default;
        tags.Add(tag);

        return tags;
    }

    private static void Call(IEcs ecs, string method, Entity entity)
    {
        switch (method)
        {
            case nameof(IEcs.Get):
                _ = ecs.Get<Transform>(entity);

                break;
            case nameof(IEcs.Set):
                ecs.Set(entity, new Transform());

                break;
            case nameof(IEcs.Mutate):
                ecs.Mutate<Transform>(entity) = new Transform();

                break;
            case nameof(IEcs.Remove):
                ecs.Remove<Transform>(entity);

                break;
            case nameof(IEcs.GetComponents):
                ecs.GetComponents(entity);

                break;
            case nameof(IEcs.Destroy):
                ecs.Destroy(entity);

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(method), method, "The test has no such call.");
        }
    }

    // Runs the action while a loop over the transforms is open.
    private static void RunInLoop(IEcs ecs, Action action)
    {
        foreach (EcsChunk<Transform> _ in ecs.Query<Transform>())
        {
            action();
        }
    }

    private static void LeaveLoop(IEcs ecs)
    {
        foreach (EcsChunk<Transform> _ in ecs.Query<Transform>())
        {
            break;
        }
    }

    private static void Place(EcsQuery<EcsMutableChunk<Transform>> query, float x)
    {
        foreach (EcsMutableChunk<Transform> chunk in query)
        {
            foreach (ref Transform transform in chunk.First)
            {
                transform.Position = new Vector3(x, 0, 0);
            }
        }
    }

    private static void PlaceAndTag(EcsQuery<EcsMutableChunk<Transform, Tags>> query, float x, Tag tag)
    {
        foreach (EcsMutableChunk<Transform, Tags> chunk in query)
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                chunk.First[i].Position = new Vector3(x, 0, 0);
                chunk.Second[i].Add(tag);
            }
        }
    }

    private static List<Entity> Collect(EcsQuery<EcsChunk> query)
    {
        List<Entity> found = [];
        foreach (EcsChunk chunk in query)
        {
            found.AddRange(chunk.Entities);
        }

        return found;
    }

    private static List<Entity> Collect(EcsQuery<EcsChunk<Transform>> query)
    {
        List<Entity> found = [];
        foreach (EcsChunk<Transform> chunk in query)
        {
            found.AddRange(chunk.Entities);
        }

        return found;
    }

    private static List<Entity> Collect(EcsQuery<EcsChunk<Transform, Tags>> query)
    {
        List<Entity> found = [];
        foreach (EcsChunk<Transform, Tags> chunk in query)
        {
            found.AddRange(chunk.Entities);
        }

        return found;
    }

    private static Dictionary<Entity, float> CollectPositions(EcsQuery<EcsChunk<Transform>> query)
    {
        Dictionary<Entity, float> found = [];
        foreach (EcsChunk<Transform> chunk in query)
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                found[chunk.Entities[i]] = chunk.First[i].Position.X;
            }
        }

        return found;
    }

    // The positions that a loop in a loop over the transforms gives, with one entity in each chunk.
    private static List<(float Outer, float Inner)> CollectPairs(IEcs ecs)
    {
        List<(float Outer, float Inner)> pairs = [];
        foreach (EcsChunk<Transform> outer in ecs.Query<Transform>())
        {
            foreach (EcsChunk<Transform> inner in ecs.Query<Transform>())
            {
                pairs.Add((outer.First[0].Position.X, inner.First[0].Position.X));
            }
        }

        return pairs;
    }

    // The version at which the one chunk of transforms was last written.
    private static long GetWritten(IEcs ecs)
    {
        long written = 0;
        foreach (EcsChunk<Transform> chunk in ecs.Query<Transform>())
        {
            written = chunk.Written;
        }

        return written;
    }

    private struct Undeclared : IComponent;
}
