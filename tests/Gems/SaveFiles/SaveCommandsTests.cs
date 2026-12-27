using System.Linq;
using Magic.Ecs.Components;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.SaveFiles.Tests;

/// <summary>
/// <c>save</c> writes the game to a file by its name, and <c>load</c> puts the game back as that file holds it.
/// </summary>
[Collection<ArchWorlds>]
public sealed class SaveCommandsTests
{
    private const string SavePath = "User/Tests/Saves/First.save";

    [Fact]
    public void LoadPutsBackAnEntityThatWasDestroyedAfterTheSave()
    {
        using CliRun cli = CreateRun();
        World world = cli.Run.Get<World>();
        cli.Enter("save First");
        world.Destroy(cli.Run.GetEntities()[0]);

        cli.Enter("load First");

        Assert.Equal([0, 1], GetOwnerIndices(cli.Run));
    }

    [Fact]
    public void LoadTakesTheSaveOfTheNameThatItGets()
    {
        using CliRun cli = CreateRun();
        World world = cli.Run.Get<World>();
        cli.Enter("save First");
        world.Destroy(cli.Run.GetEntities()[0]);
        cli.Enter("save Second");

        cli.Enter("load First");

        Assert.Equal([0, 1], GetOwnerIndices(cli.Run));
    }

    [Fact]
    public void LoadOfANameWithNoSaveFailsWithThatName()
    {
        using CliRun cli = CreateRun();
        Lines lines = new();
        using Subscription sink = cli.Run.Get<Log>().Register(lines);

        cli.Enter("load Never");

        Assert.Contains(lines.Messages, line => line.Contains("Never was not loaded", StringComparison.Ordinal));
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
        Lines lines = new();
        using Subscription sink = cli.Run.Get<Log>().Register(lines);

        cli.Enter("save First");

        Assert.Contains(
            lines.Messages,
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
        Lines lines = new();
        using Subscription sink = cli.Run.Get<Log>().Register(lines);

        cli.Enter("load First");

        Assert.Contains(
            lines.Messages,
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
        cli.Run.Get<World>().Destroy(cli.Run.GetEntities()[0]);

        cli.Enter("load First");

        Assert.Equal([1], GetOwnerIndices(cli.Run));
    }

    // A run with the save commands and the yard open: the two entities of its tree.
    private static CliRun CreateRun()
    {
        CliRun cli = new(Scene.Assets, Scene.Register, Registration.Register);
        cli.Enter("open Yard");

        return cli;
    }

    // Which of the entities of the tree are in the world, by the place that the files of the yard give each.
    private static IEnumerable<int> GetOwnerIndices(TestRun run) =>
        run.GetEntities().Select(entity => run.Get<World>().Get<Owner>(entity).Index).Order();
}
