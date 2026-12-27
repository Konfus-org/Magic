using System.CommandLine;
using Magic.Graphics.Output;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.CLI;

/// <summary>
/// The CLI runs each typed line against the commands of each gem.
/// </summary>
[Collection<ArchWorlds>]
public sealed class CliTests
{
    [Fact]
    public void ALineRunsTheCommandThatAnotherGemAdds()
    {
        List<string> ran = [];
        using CliRun cli = new(gem => gem.Command(_ => Create("ping", ran)));

        cli.Enter("ping");

        Assert.Equal(["ping"], ran);
    }

    [Fact]
    public void TwoGemsPutTheirSubcommandsUnderOneCommandOfTheSameName()
    {
        List<string> ran = [];
        using CliRun cli = new(
            gem => gem.Command(_ => new Command("tools", "The tools of the first gem") { Create("first", ran) }),
            gem => gem.Command(_ => new Command("tools", "The tools of the second gem") { Create("second", ran) })
        );

        cli.Enter("tools first");
        cli.Enter("tools second");

        Assert.Equal(["first", "second"], ran);
    }

    [Fact]
    public void AGemPutsItsSubcommandUnderACommandOfTheCli()
    {
        List<string> ran = [];
        using CliRun cli = new(gem =>
            gem.Command(_ => new Command("save", "The saves of the game") { Create("game", ran) })
        );

        cli.Enter("save game");

        Assert.Equal(["game"], ran);
    }

    [Fact]
    public void ALineWithAnArgumentThatItsCommandDoesNotTakeRunsNothing()
    {
        List<string> ran = [];
        using CliRun cli = new(gem => gem.Command(_ => Create("ping", ran)));

        cli.Enter("ping twice");

        Assert.Empty(ran);
    }

    [Fact]
    public void ALineOfACommandThatNoGemHasRunsNothing()
    {
        List<string> ran = [];
        using CliRun cli = new(gem => gem.Command(_ => Create("ping", ran)));

        cli.Enter("pong");

        Assert.Empty(ran);
    }

    [Fact]
    public void AnEmptyLineRunsNothing()
    {
        List<string> ran = [];
        using CliRun cli = new(gem => gem.Command(_ => Create("ping", ran)));

        cli.Enter("   ");

        Assert.Empty(ran);
    }

    [Fact]
    public void SingleQuotesKeepTheWordsOfOneArgumentTogether()
    {
        using CliRun cli = new();

        cli.Enter("set Rendering.Output.ColorBits '4'");

        Assert.Equal(4, cli.Run.Get<OutputSettings>().ColorBits);
    }

    // A command that keeps its name when it runs.
    private static Command Create(string name, List<string> ran)
    {
        Command command = new(name, "Keeps its name when it runs");
        command.SetAction(_ => ran.Add(name));

        return command;
    }
}
