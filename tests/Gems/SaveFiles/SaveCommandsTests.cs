using Magic.Ecs;
using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.SaveFiles.Tests;

/// <summary>
/// <c>save</c> writes the game to a file by its name, and <c>load</c> puts the game back as that file holds it.
/// </summary>
public sealed class SaveCommandsTests
{
    [Fact]
    public void LoadPutsBackAnEntityThatWasDestroyedAfterTheSave()
    {
        using CliRun cli = CreateRun();
        World world = cli.Run.Get<World>();
        cli.Enter("save First");
        world.Destroy(GetEntities(world)[0]);

        cli.Enter("load First");

        Assert.Equal(2, GetEntities(world).Count);
    }

    [Fact]
    public void LoadTakesTheSaveOfTheNameThatItGets()
    {
        using CliRun cli = CreateRun();
        World world = cli.Run.Get<World>();
        cli.Enter("save First");
        world.Destroy(GetEntities(world)[0]);
        cli.Enter("save Second");

        cli.Enter("load First");

        Assert.Equal(2, GetEntities(world).Count);
    }

    [Fact]
    public void LoadOfANameWithNoSaveLeavesTheWorld()
    {
        using CliRun cli = CreateRun();
        World world = cli.Run.Get<World>();
        world.Destroy(GetEntities(world)[0]);

        cli.Enter("load Never");

        Assert.Single(GetEntities(world));
    }

    [Fact]
    public void SaveLeavesTheWorld()
    {
        using CliRun cli = CreateRun();

        cli.Enter("save First");

        Assert.Equal([new AssetHandle<Domain>(Scene.YardId)], cli.Run.Get<World>().Domains);
    }

    // A run with the save commands and the yard open: the two entities of its tree.
    private static CliRun CreateRun()
    {
        CliRun cli = new(Scene.Register, Registration.Register);
        Scene.Write(cli.Run);
        cli.Enter("open Yard");

        return cli;
    }

    private static List<Entity> GetEntities(World world)
    {
        List<Entity> entities = [];
        foreach (EcsChunk chunk in world.Query())
        {
            entities.AddRange(chunk.Entities);
        }

        return entities;
    }
}
