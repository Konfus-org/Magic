using Magic.CLI;
using Magic.Files;
using Magic.Graphics.Output;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.CLI;

/// <summary>
/// The commands of a run: each typed line runs against the commands of each gem.
/// </summary>
public sealed class CommandsTests
{
    [Fact]
    public void ALineRunsTheCommandThatAnotherGemAdds()
    {
        List<string> ran = [];
        using CliRun cli = new(gem => gem.Command(_ => Create("ping", ran)));

        cli.Enter("ping");

        Assert.Equal(["ping"], ran);
    }

    [Theory]
    [InlineData("tools first")]
    [InlineData("tools second")]
    public void TwoGemsPutTheirSubcommandsUnderOneCommandOfTheSameName(string line)
    {
        List<string> ran = [];
        using CliRun cli = new(
            gem =>
                gem.Command(_ => new Command("tools", "The tools of the first gem"))
                    .Command(_ => Create("tools first", ran)),
            gem =>
                gem.Command(_ => new Command("tools", "The tools of the second gem"))
                    .Command(_ => Create("tools second", ran))
        );

        cli.Enter(line);

        Assert.Equal([line], ran);
    }

    [Fact]
    public void AGemPutsItsSubcommandUnderACommandOfTheCli()
    {
        List<string> ran = [];
        using CliRun cli = new(gem =>
            gem.Command(_ => new Command("save", "The saves of the game")).Command(_ => Create("save game", ran))
        );

        cli.Enter("save game");

        Assert.Equal(["save game"], ran);
    }

    [Fact]
    public void ALineWithAnArgumentThatItsCommandDoesNotTakeFailsWithTheArgument()
    {
        using CliRun cli = new(gem => gem.Command(_ => Create("ping", [])));

        cli.Enter("ping twice");

        Assert.Contains("twice", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void ALineOfACommandThatNoGemHasFailsWithTheCommand()
    {
        using CliRun cli = new();

        cli.Enter("pong");

        Assert.Contains("pong", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyLineIsNoError()
    {
        using CliRun cli = new();

        cli.Enter("   ");

        Assert.Empty(cli.Errors);
    }

    [Fact]
    public void SingleQuotesKeepTheWordsOfOneArgumentTogether()
    {
        using CliRun cli = new();

        cli.Enter("set Rendering.Output.ColorBits '4'");

        Assert.Equal(4, cli.Run.Get<OutputSettings>().ColorBits);
    }

    [Fact]
    public async Task ALineOfAnUnknownCommandSaysWhichWordIsUnknown()
    {
        Commands commands = CreateCommands();

        Result<string> ran = await commands.RunAsync("pong", TestContext.Current.CancellationToken);

        Assert.Contains("pong", ran.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ping")]
    [InlineData("Answers")]
    [InlineData("tools")]
    public async Task HelpNamesEachCommandWithWhatItDoes(string text)
    {
        Commands commands = CreateCommands(new Command("ping", "Answers"), new Command("tools first", "Works"));

        Result<string> ran = await commands.RunAsync("help", TestContext.Current.CancellationToken);

        Assert.Contains(text, ran.Value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--count")]
    [InlineData("How many")]
    [InlineData("7")]
    public async Task TheHelpOfACommandNamesEachParameterWithItsTextAndDefault(string text)
    {
        Command ping = new("ping", "Answers", _ => Command.Done)
        {
            Parameters = [new Parameter<int>("--count", "How many", 7)],
        };
        Commands commands = CreateCommands(ping);

        Result<string> ran = await commands.RunAsync("ping --help", TestContext.Current.CancellationToken);

        Assert.Contains(text, ran.Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheFirstCommandOfANameKeepsIt()
    {
        List<string> ran = [];
        Command first = new("ping", "The first", _ => Command.Done);
        Commands commands = CreateCommands(first, Create("ping", ran));

        await commands.RunAsync("ping", TestContext.Current.CancellationToken);

        Assert.Empty(ran);
    }

    [Theory]
    [InlineData("Shed")]
    [InlineData("Barn")]
    public void ACommandOfANameThatAnotherGemHasIsAnErrorThatNamesEachGem(string gem)
    {
        Log log = new(new FakeTime());
        Lines lines = new();
        using Subscription sink = log.Register(lines);
        Commands commands = new(new MemoryFileSystem(), JsonDialect.CreateCore(), log);
        using Subscription shed = commands.Register("Shed", [new Command("ping", "The first", _ => Command.Done)]);

        using Subscription barn = commands.Register("Barn", [new Command("ping", "The second", _ => Command.Done)]);

        Assert.Contains(gem, Assert.Single(lines.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACommandGoesWhenItsGemEnds()
    {
        Commands commands = CreateCommands();
        Subscription registered = commands.Register("Shed", [new Command("ping", "Answers", _ => Command.Done)]);
        registered.Dispose();

        Result<string> after = await commands.RunAsync("ping", TestContext.Current.CancellationToken);

        Assert.False(after.Ok);
    }

    [Fact]
    public async Task ACommandThatFailsFailsItsLine()
    {
        Commands commands = CreateCommands(new Command("ping", "Fails", _ => Result.Failure("no answer")));

        Result<string> ran = await commands.RunAsync("ping", TestContext.Current.CancellationToken);

        Assert.Equal("no answer", ran.Error);
    }

    private static Commands CreateCommands(params IEnumerable<Command> given)
    {
        Commands commands = new(new MemoryFileSystem(), JsonDialect.CreateCore(), new Log(new FakeTime()));
        _ = commands.Register("Tests", given);

        return commands;
    }

    // A command that keeps its name when it runs.
    private static Command Create(string name, List<string> ran) =>
        new(
            name,
            "Keeps its name when it runs",
            _ =>
            {
                ran.Add(name);

                return Command.Done;
            }
        );
}
