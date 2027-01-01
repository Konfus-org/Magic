using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Magic.Ecs;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.WorldPersistence.Tests;

/// <summary>
/// <c>save</c> writes the game to a file by its name, and <c>load</c> puts the game back as that file holds it.
/// </summary>
public sealed class SaveCommandsTests
{
    private const string SavePath = "User/Tests/Saves/First.save";

    [Fact]
    public void LoadPutsBackAnEntityThatWasDestroyedAfterTheSave()
    {
        using CliRun cli = CreateRun();
        World world = cli.Run.Get<World>();
        cli.Enter("save First");
        world.Entities.Destroy(cli.Run.GetEntities()[0]);

        cli.Enter("load First");

        Assert.Equal([0, 1], GetIndices(cli.Run));
    }

    [Fact]
    public void LoadTakesTheSaveOfTheNameThatItGets()
    {
        using CliRun cli = CreateRun();
        World world = cli.Run.Get<World>();
        cli.Enter("save First");
        world.Entities.Destroy(cli.Run.GetEntities()[0]);
        cli.Enter("save Second");

        cli.Enter("load First");

        Assert.Equal([0, 1], GetIndices(cli.Run));
    }

    [Fact]
    public void LoadOfANameWithNoSaveFailsWithThatName()
    {
        using CliRun cli = CreateRun();

        cli.Enter("load Never");

        Assert.Contains(
            cli.Run.Logged.Messages,
            line => line.Contains("Never was not loaded", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void SaveWritesTheFileOfItsNameInTheFolderOfTheProject()
    {
        using CliRun cli = CreateRun();

        cli.Enter("save First");

        Assert.True(cli.Run.Files.FileExists(SavePath));
    }

    [Fact]
    public void SaveFailsWithTheReasonWhenItsFileIsNotWritten()
    {
        using CliRun cli = CreateRun();
        cli.Run.Files.IsFull = true;

        cli.Enter("save First");

        Assert.Contains(
            cli.Run.Logged.Messages,
            line =>
                line.Contains("was not saved as First", StringComparison.Ordinal)
                && line.Contains("the disk is full", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void LoadOfADamagedSaveFailsWithTheReason()
    {
        using CliRun cli = CreateRun();
        cli.Run.Files.WriteText(SavePath, "not a save");

        cli.Enter("load First");

        Assert.Contains(
            cli.Run.Logged.Messages,
            line =>
                line.Contains("First was not loaded", StringComparison.Ordinal)
                && line.Contains("header", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void LoadOfADamagedSaveLeavesTheWorld()
    {
        using CliRun cli = CreateRun();
        cli.Enter("save First");
        byte[] bytes = cli.Run.Files.ReadBytes(SavePath).Value ?? [];
        cli.Run.Files.WriteBytes(SavePath, bytes[..^1]);
        cli.Run.Get<World>().Entities.Destroy(cli.Run.GetEntities()[0]);

        cli.Enter("load First");

        Assert.Equal([1], GetIndices(cli.Run));
    }

    [Fact]
    public void LoadPutsBackTheOtherEntitiesOfASaveWithAComponentThatDoesNotFit()
    {
        using CliRun cli = CreateRun();
        World world = cli.Run.Get<World>();
        world.Entities.Create([new Transform(), new Sound()]);
        cli.Enter("save First");
        ReplaceInSave(cli, "\"id\":7014,", "\"id\":1,");
        world.Entities.Destroy(cli.Run.GetEntities()[0]);

        cli.Enter("load First");

        Assert.Equal(3, cli.Run.GetEntities().Length);
    }

    // A run with the save commands and the yard open: its two entities.
    private static CliRun CreateRun()
    {
        CliRun cli = new(Scene.Assets, Scene.Register, Registration.Register);
        cli.Enter("open Yard");

        return cli;
    }

    // Changes the text of the save, as if other code wrote it.
    private static void ReplaceInSave(CliRun cli, string old, string replacement)
    {
        string text = Encoding.UTF8.GetString(cli.Run.Files.ReadBytes(SavePath).Value ?? []);
        cli.Run.Files.WriteText(SavePath, text.Replace(old, replacement, StringComparison.Ordinal));
    }

    // Which of the entities of the yard are in the world, by the place that the file of the yard gives each.
    private static IEnumerable<int> GetIndices(TestRun run)
    {
        World world = run.Get<World>();
        ImmutableArray<Entity> yard = world.Domains.Single().Entities;

        return Enumerable.Range(0, yard.Length).Where(index => world.Entities.IsAlive(yard[index]));
    }
}
