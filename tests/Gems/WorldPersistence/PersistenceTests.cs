using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Magic.Ecs;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.WorldPersistence.Tests;

/// <summary>
/// What a save keeps of the world, and what a restore puts back.
/// </summary>
/// <remarks>
/// Each test has the yard loaded: a domain of two entities, each with a transform.
/// </remarks>
public sealed class PersistenceTests
{
    [Fact]
    public void RestoreLoadsTheDomainsOfTheSaveAtTheirPositions()
    {
        using TestRun run = CreateRun(new Vector3(0, 5, 0));
        byte[] saved = run.SaveWorld();
        run.Get<World>().UnloadAll();

        Restore(run, saved);

        Assert.Equal(
            [(new AssetHandle<Domain>(Scene.YardId), new Vector3(0, 5, 0))],
            run.Get<World>().Domains.Select(static domain => (domain.Asset, domain.Position))
        );
    }

    [Fact]
    public void RestoreGivesAnEntityOfADomainTheStateThatItHadAtTheSave()
    {
        using TestRun run = CreateRun(Vector3.Zero);
        World world = run.Get<World>();
        Transform moved = new() { Position = new Vector3(1, 2, 3) };
        world.Entities.Set(world.Domains[0].Entities[0], moved);
        byte[] saved = run.SaveWorld();
        world.Entities.Set(world.Domains[0].Entities[0], new Transform());

        Restore(run, saved);

        Assert.Equal(moved, world.Entities.Get<Transform>(world.Domains[0].Entities[0]));
    }

    [Fact]
    public void RestoreBringsBackAnEntityOfADomainThatWasDestroyedAfterTheSave()
    {
        using TestRun run = CreateRun(Vector3.Zero);
        World world = run.Get<World>();
        byte[] saved = run.SaveWorld();
        world.Entities.Destroy(world.Domains[0].Entities[0]);

        Restore(run, saved);

        Assert.Equal(2, run.GetEntities().Length);
    }

    [Fact]
    public void RestoreLeavesOutAnEntityOfADomainThatWasDestroyedBeforeTheSave()
    {
        using TestRun run = CreateRun(Vector3.Zero);
        World world = run.Get<World>();
        world.Entities.Destroy(world.Domains[0].Entities[0]);
        byte[] saved = run.SaveWorld();

        Restore(run, saved);

        Assert.Equal([world.Domains[0].Entities[1]], run.GetEntities());
    }

    [Fact]
    public void RestoreBringsBackAnEntityOfNoDomain()
    {
        using TestRun run = CreateRun(Vector3.Zero);
        World world = run.Get<World>();
        Entity made = world.Entities.Create([new Camera()]);
        byte[] saved = run.SaveWorld();
        world.Entities.Destroy(made);

        Restore(run, saved);

        Assert.Single(run.GetEntities(), world.Entities.Has<Camera>);
    }

    [Fact]
    public void RestoreGivesAnEntityNoComponentThatWasRemovedBeforeTheSave()
    {
        using TestRun run = CreateRun(Vector3.Zero);
        World world = run.Get<World>();
        world.Entities.Remove<Transform>(world.Domains[0].Entities[0]);
        byte[] saved = run.SaveWorld();

        Restore(run, saved);

        Assert.False(world.Entities.Has<Transform>(world.Domains[0].Entities[0]));
    }

    [Fact]
    public void RestoreSetsThePauseAndTheTimeScaleOfTheSave()
    {
        using TestRun run = CreateRun(Vector3.Zero);
        World world = run.Get<World>();
        world.IsPaused = true;
        world.TimeScale = 3;
        byte[] saved = run.SaveWorld();
        world.IsPaused = false;
        world.TimeScale = 1;

        Restore(run, saved);

        Assert.Equal((true, 3), (world.IsPaused, world.TimeScale));
    }

    [Fact]
    public void ASaveHoldsOnlyTheEntitiesOfADomainThatChanged()
    {
        using TestRun run = CreateRun(Vector3.Zero);
        World world = run.Get<World>();
        world.Entities.Set(world.Domains[0].Entities[1], new Transform { Position = new Vector3(1, 2, 3) });

        Result<SaveData> saved = run.Get<SaveSerializer>().Read(run.SaveWorld());

        Assert.Equal([1], saved.Value?.Domains.Single().Changed.Keys ?? []);
    }

    [Fact]
    public void RestoreOfASaveThatDoesNotReadLeavesTheWorld()
    {
        using TestRun run = CreateRun(Vector3.Zero);
        ImmutableArray<Entity> before = run.GetEntities();

        Restore(run, [1, 2, 3]);

        Assert.Equal(before, run.GetEntities());
    }

    // A run that can save, with the yard loaded at the position.
    private static TestRun CreateRun(Vector3 position)
    {
        TestRun run = new(Scene.Assets, FakeEcs.Register, Scene.Register, Registration.Register);
        Task load = run.Get<World>()
            .LoadAsync(new AssetHandle<Domain>(Scene.YardId), position, null, CancellationToken.None);
        run.UpdateUntil(() => load.IsCompleted);

        return run;
    }

    private static void Restore(TestRun run, byte[] saved)
    {
        Task restore = run.Get<World>().RestoreAsync(saved, null, CancellationToken.None);
        run.UpdateUntil(() => restore.IsCompleted);
    }
}
