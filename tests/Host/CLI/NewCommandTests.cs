using Magic.CLI;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Host.Tests.CLI;

/// <summary>
/// <c>Magic new</c>, which makes a project or a gem with <c>dotnet new</c>.
/// </summary>
public sealed class NewCommandTests
{
    [Fact]
    public void NewStartsDotnetNewWithTheTemplateOfMagic()
    {
        List<string> started = [];

        Run(new Lines(), Start, "project", "Garden");

        Assert.Equal(["dotnet new magic-project --name Garden"], started);

        Result<int> Start(string program, IReadOnlyList<string> arguments)
        {
            started.Add($"{program} {string.Join(' ', arguments)}");

            return Result.Success(0);
        }
    }

    [Fact]
    public void NewGivesTheOptionsThatItDoesNotKnowToDotnetNew()
    {
        List<string> given = [];

        Run(new Lines(), Start, "gem", "Rain", "-o", "Gems/Rain", "--force");

        Assert.Equal(["-o", "Gems/Rain", "--force"], given[^3..]);

        Result<int> Start(string program, IReadOnlyList<string> arguments)
        {
            given.AddRange(arguments);

            return Result.Success(0);
        }
    }

    [Fact]
    public void ADotnetThatDoesNotStartIsAnErrorWithTheReason()
    {
        Lines lines = new();

        Run(lines, static (_, _) => Result.Failure("no such program"), "project", "Garden");

        Assert.Contains("no such program", Assert.Single(lines.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void ADotnetThatFailsIsAnErrorWithItsExitCode()
    {
        Lines lines = new();

        Run(lines, static (_, _) => Result.Success(103), "project", "Garden");

        Assert.Contains("103", Assert.Single(lines.Errors), StringComparison.Ordinal);
    }

    private static void Run(
        Lines lines,
        Func<string, IReadOnlyList<string>, Result<int>> runProcess,
        params string[] arguments
    )
    {
        Log log = new(new FakeTime());
        using Subscription logged = log.Register(lines);

        NewCommand.CreateCommand(runProcess, log).Parse(arguments).Invoke();
    }
}
