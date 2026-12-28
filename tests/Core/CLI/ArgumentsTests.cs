using Magic.CLI;
using Magic.Files;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.CLI;

/// <summary>
/// The arguments of a command: what a line gives for each kind of parameter, and what a line that leaves one out gives.
/// </summary>
public sealed class ArgumentsTests
{
    [Fact]
    public async Task APositionalParameterIsTheWordAtItsPlace()
    {
        (_, IReadOnlyList<string> read) = await ReadAsync("read a b", new Parameter<string>("second", "Two"));

        Assert.Equal("b", Assert.Single(read));
    }

    [Fact]
    public async Task ALineThatLeavesOutAParameterThatItMustGiveFails()
    {
        (Result<string> ran, _) = await ReadAsync("read a", new Parameter<string>("second", "Two"));

        Assert.False(ran.Ok);
    }

    [Fact]
    public async Task AParameterThatTheLineLeavesOutIsItsFallback()
    {
        (_, IReadOnlyList<string> read) = await ReadAsync("read a", new Parameter<string>("second", "Two", "none"));

        Assert.Equal("none", Assert.Single(read));
    }

    [Fact]
    public async Task AParameterOfManyWordsTakesTheRestOfTheLine()
    {
        (_, IReadOnlyList<string[]> read) = await ReadAsync(
            "read a 1 -2 3",
            new Parameter<string[]>("rest", "All", [])
        );

        Assert.Equal(["1", "-2", "3"], Assert.Single(read));
    }

    [Fact]
    public async Task ANamedParameterIsTheWordAfterItsName()
    {
        (_, IReadOnlyList<int> read) = await ReadAsync(
            "read --count 3 a",
            new Parameter<int>("--count", "How many", 1)
        );

        Assert.Equal(3, Assert.Single(read));
    }

    [Fact]
    public async Task ANamedParameterThatTheLineLeavesOutIsItsFallback()
    {
        (_, IReadOnlyList<int> read) = await ReadAsync("read a", new Parameter<int>("--count", "How many", 1));

        Assert.Equal(1, Assert.Single(read));
    }

    [Fact]
    public async Task AWordThatIsNoNumberFailsTheLineOfANumber()
    {
        (Result<string> ran, _) = await ReadAsync("read a --count x", new Parameter<int>("--count", "How many", 1));

        Assert.False(ran.Ok);
    }

    [Theory]
    [InlineData("read a --all", true)]
    [InlineData("read a", false)]
    public async Task AFlagIsTrueWhenTheLineNamesIt(string line, bool isNamed)
    {
        (_, IReadOnlyList<bool> read) = await ReadAsync(line, new Parameter<bool>("--all", "Each one", false));

        Assert.Equal(isNamed, Assert.Single(read));
    }

    [Fact]
    public async Task ANamedParameterOfManyWordsTakesEachWordAfterItsName()
    {
        (_, IReadOnlyList<string[]> read) = await ReadAsync(
            "read a --names b c",
            new Parameter<string[]>("--names", "Which", [])
        );

        Assert.Equal(["b", "c"], Assert.Single(read));
    }

    // How line ended, and what it gave for asked, the second parameter of the command read, if the command ran.
    private static async Task<(Result<string> Ran, IReadOnlyList<T> Read)> ReadAsync<T>(string line, Parameter<T> asked)
    {
        List<T> read = [];
        Commands commands = new(new MemoryFileSystem(), JsonDialect.CreateCore(), new Log(new FakeTime()));
        Command command = new(
            "read",
            "Keeps what the line gives",
            arguments =>
            {
                read.Add(arguments.Get(asked));

                return Command.Done;
            }
        )
        {
            Parameters = [new Parameter<string>("first", "The first word"), asked],
        };
        using Subscription registered = commands.Register("Tests", [command]);
        Result<string> ran = await commands.RunAsync(line, TestContext.Current.CancellationToken).ConfigureAwait(false);

        return (ran, read);
    }
}
