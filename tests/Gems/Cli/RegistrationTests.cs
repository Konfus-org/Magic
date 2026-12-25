using Magic.Testing;
using Xunit;

namespace Magic.Cli.Tests;

/// <summary>
/// The commands of the gem that have no class of their own: <c>exit</c> and <c>restart</c> end the run.
/// </summary>
public sealed class RegistrationTests
{
    [Fact]
    public void ExitEndsTheRun()
    {
        using CliRun cli = new();

        cli.Enter("exit");

        Assert.True(cli.Run.Get<App>().Lifetime.IsCancellationRequested);
    }

    [Fact]
    public void RestartEndsTheRun()
    {
        using CliRun cli = new();

        cli.Enter("restart");

        Assert.True(cli.Run.Get<App>().Lifetime.IsCancellationRequested);
    }
}
