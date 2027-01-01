using System.Linq;
using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>open</c> with a domain of the running project opens it in place of the world.
/// </summary>
public sealed class OpenCommandTests
{
    [Fact]
    public void OpenOpensADomainByTheNameOfItsFile()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("open Yard");

        Assert.Equal(
            [new AssetHandle<Domain>(Scene.YardId)],
            cli.Run.Get<World>().Domains.Select(static domain => domain.Asset)
        );
    }

    [Fact]
    public void OpenOpensADomainByItsPath()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("open Tests/Yard.domain");

        Assert.Equal(
            [new AssetHandle<Domain>(Scene.YardId)],
            cli.Run.Get<World>().Domains.Select(static domain => domain.Asset)
        );
    }

    [Fact]
    public void OpenOfADomainThatTheProjectDoesNotHaveFailsWithItsName()
    {
        using CliRun cli = new(Scene.Assets, Scene.Register);

        cli.Enter("open Field.domain");

        Assert.Contains("Field.domain", Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void OpenOfAProjectFileMakesItTheProjectOfTheNextRun()
    {
        using CliRun cli = new();
        cli.Run.Files.WriteText("Games/Garden.magic", """{ "name": "Garden", "gems": [] }""");

        cli.Enter("open Games/Garden.magic");

        Assert.Equal("Garden", cli.Run.Get<App>().Project?.Name);
    }

    [Fact]
    public void OpenOfAProjectThatIsNotThereLeavesTheRun()
    {
        using CliRun cli = new();

        cli.Enter("open Games/Garden.magic");

        Assert.False(cli.Run.Get<App>().Lifetime.IsCancellationRequested);
    }
}
