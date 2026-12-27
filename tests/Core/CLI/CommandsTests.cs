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
[Collection<ArchWorlds>]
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

    [Fact]
    public void TwoGemsPutTheirSubcommandsUnderOneCommandOfTheSameName()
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

        cli.Enter("tools first");
        cli.Enter("tools second");

        Assert.Equal(["tools first", "tools second"], ran);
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

    [Fact]
    public async Task ALineOfAnUnknownCommandSaysWhichWordIsUnknown()
    {
        Commands commands = CreateCommands();

        Result<string> ran = await commands.RunAsync("pong", TestContext.Current.CancellationToken);

        Assert.Contains("pong", ran.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelpNamesEachCommand()
    {
        Commands commands = CreateCommands(new Command("ping", "Answers"), new Command("tools first", "Works"));

        Result<string> ran = await commands.RunAsync("help", TestContext.Current.CancellationToken);

        Assert.All(["ping", "Answers", "tools"], text => Assert.Contains(text, ran.Value, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheHelpOfACommandNamesItsParameters()
    {
        Command ping = new("ping", "Answers", _ => Command.Done)
        {
            Parameters = [new Parameter<int>("--count", "How many", 7)],
        };
        Commands commands = CreateCommands(ping);

        Result<string> ran = await commands.RunAsync("ping --help", TestContext.Current.CancellationToken);

        Assert.All(["--count", "How many", "7"], text => Assert.Contains(text, ran.Value, StringComparison.Ordinal));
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

    [Fact]
    public void ACommandOfANameThatAnotherGemHasIsAnErrorThatNamesBothGems()
    {
        Log log = new(new FakeTime());
        Lines lines = new();
        using Subscription sink = log.Register(lines);
        Commands commands = new(new MemoryFileSystem(), JsonDialect.CreateCore(), log);
        using Subscription shed = commands.Register("Shed", [new Command("ping", "The first", _ => Command.Done)]);

        using Subscription barn = commands.Register("Barn", [new Command("ping", "The second", _ => Command.Done)]);

        string error = Assert.Single(lines.Messages);
        Assert.All(["Shed", "Barn"], gem => Assert.Contains(gem, error, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACommandGoesWhenItsGemEnds()
    {
        Commands commands = CreateCommands();
        Subscription registered = commands.Register("Shed", [new Command("ping", "Answers", _ => Command.Done)]);
        await commands.RunAsync("ping", TestContext.Current.CancellationToken);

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
