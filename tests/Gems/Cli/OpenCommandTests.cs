using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// <c>open</c> with a domain of the running project opens it in place of the world.
/// </summary>
public sealed class OpenCommandTests
{
    [Fact]
    public void OpenOpensADomainByTheNameOfItsFile()
    {
        using CliRun cli = new(Scene.Register);
        Scene.Write(cli.Run);

        cli.Enter("open Yard");

        Assert.Equal([new AssetHandle<Domain>(Scene.YardId)], cli.Run.Get<World>().Domains);
    }

    [Fact]
    public void OpenOpensADomainByItsPath()
    {
        using CliRun cli = new(Scene.Register);
        Scene.Write(cli.Run);

        cli.Enter("open Tests/Yard.domain");

        Assert.Equal([new AssetHandle<Domain>(Scene.YardId)], cli.Run.Get<World>().Domains);
    }

    [Fact]
    public void OpenOfADomainThatTheProjectDoesNotHaveLeavesTheWorld()
    {
        using CliRun cli = new(Scene.Register);
        Scene.Write(cli.Run);

        cli.Enter("open Field.domain");

        Assert.Empty(cli.Run.Get<World>().Domains);
    }
}
