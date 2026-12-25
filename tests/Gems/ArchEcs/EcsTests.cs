using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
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

        Assert.All(created, entity => Assert.True(ecs.IsAlive(entity)));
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

        Assert.Equal(2, ecs.Get<Transform>(created[1]).Position.X);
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

        Assert.Equal(3, ecs.Get<Transform>(entity).Position.X);
    }

    [Fact]
    public void SetAddsAComponentThatTheEntityDoesNotHave()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([new Tags()]);

        ecs.Set(entity, CreateTransform(4));

        Assert.True(ecs.Has<Transform>(entity));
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
        Entity entity = ecs.Create([new Transform(), new Tags()]);

        IComponent[] components = ecs.GetComponents(entity);

        Assert.Equal(2, components.Length);
    }

    [Fact]
    public void AQueryWithNoComponentGivesEachEntity()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        ecs.Create([new Transform()]);
        ecs.Create([new Tags()]);

        int count = 0;
        foreach (EcsChunk chunk in ecs.Query())
        {
            count += chunk.Entities.Length;
        }

        Assert.Equal(2, count);
    }

    [Fact]
    public void AQueryOfOneComponentGivesOnlyTheEntitiesThatHaveIt()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity moved = ecs.Create([new Transform()]);
        ecs.Create([new Tags()]);

        List<Entity> found = [];
        foreach (EcsChunk<Transform> chunk in ecs.Query<Transform>())
        {
            found.AddRange(chunk.Entities);
        }

        Assert.Equal([moved], found);
    }

    [Fact]
    public void AQueryOfTwoComponentsGivesOnlyTheEntitiesThatHaveBoth()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        ecs.Create([new Transform()]);
        Entity both = ecs.Create([new Transform(), new Tags()]);

        List<Entity> found = [];
        foreach (EcsChunk<Transform, Tags> chunk in ecs.Query<Transform, Tags>())
        {
            found.AddRange(chunk.Entities);
        }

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

        Dictionary<Entity, float> found = [];
        foreach (EcsChunk<Transform> chunk in ecs.Query<Transform>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                found[chunk.Entities[i]] = chunk.First[i].Position.X;
            }
        }

        Assert.Equal([1, 2, 3], created.Select(entity => found[entity]));
    }

    [Fact]
    public void AMutationWritesTheComponentsOfItsChunks()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity entity = ecs.Create([CreateTransform(1)]);

        foreach (EcsMutableChunk<Transform> chunk in ecs.Mutate<Transform>())
        {
            chunk.First[0].Position = new Vector3(9, 0, 0);
        }

        Assert.Equal(9, ecs.Get<Transform>(entity).Position.X);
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

        foreach (EcsMutableChunk<Transform> _ in ecs.Mutate<Transform>()) { }

        Assert.True(GetWritten(ecs) > seen);
    }

    [Fact]
    public void AParallelMutationWritesEachEntity()
    {
        using TestRun run = new(Registration.Register);
        IEcs ecs = run.Get<IEcs>();
        Entity[] created = new Entity[64];
        ImmutableArray<IComponent>[] entities =
        [
            .. Enumerable.Repeat<ImmutableArray<IComponent>>([CreateTransform(1)], 64),
        ];
        ecs.CreateMany(entities, created);

        ecs.MutateParallel<float, Transform>(
            10,
            static (in x, chunk) =>
            {
                foreach (ref Transform transform in chunk.First)
                {
                    transform.Position = new Vector3(x, 0, 0);
                }
            }
        );

        Assert.All(created, entity => Assert.Equal(10, ecs.Get<Transform>(entity).Position.X));
    }

    private static Transform CreateTransform(float x) => new() { Position = new Vector3(x, 0, 0) };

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
}
