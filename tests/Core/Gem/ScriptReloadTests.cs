using Magic.Gem;
using Magic.Scripting;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.Gem;

/// <summary>
/// The scripts of a gem over two runs, as a restart gives them.
/// </summary>
public sealed class ScriptReloadTests
{
    [Fact]
    public void AScriptOfTheSecondRunTakesThePartOfTheSecondRunInItsConstructor()
    {
        TestRun first = new(Register);
        CreateDebtor(first);
        first.Dispose();
        using TestRun second = new(Register);

        Debtor made = CreateDebtor(second);

        Assert.Same(second.Get<Lender>(), made.Lender);
    }

    private static void Register(GemDescription gem) =>
        gem.Provides(static _ => new Lender()).Script(static services => new Debtor(services.Get<Lender>()));

    private static Debtor CreateDebtor(TestRun run) =>
        run.Get<ScriptTypes>().Find(nameof(Debtor)).Value?.Create() as Debtor
        ?? throw new InvalidOperationException("The run made no debtor.");

    private sealed class Lender;

    private sealed class Debtor(Lender lender) : IScript
    {
        public Lender Lender => lender;
    }
}
