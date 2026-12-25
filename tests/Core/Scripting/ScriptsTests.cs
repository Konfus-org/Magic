using Magic.Scripting;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Scripting;

/// <summary>
/// The script classes that the gems of a run declare, made by name.
/// </summary>
public sealed class ScriptsTests
{
    [Fact]
    public void MakeGivesAScriptOfTheClassWithTheName()
    {
        Scripts scripts = new();
        using Subscription registered = scripts.Register("Tests", [new ScriptClass("Spinner", () => new Spinner())]);

        Result<IScript> made = scripts.Create("Spinner");

        Assert.IsType<Spinner>(made.Value);
    }

    [Fact]
    public void MakeGivesANewScriptForEachCall()
    {
        Scripts scripts = new();
        using Subscription registered = scripts.Register("Tests", [new ScriptClass("Spinner", () => new Spinner())]);

        Result<IScript> first = scripts.Create("Spinner");
        Result<IScript> second = scripts.Create("Spinner");

        Assert.NotSame(first.Value, second.Value);
    }

    [Fact]
    public void MakeFailsForANameThatNoGemDeclares()
    {
        Scripts scripts = new();

        Result<IScript> made = scripts.Create("Spinner");

        Assert.False(made.Ok);
    }

    [Fact]
    public void MakeFailsAfterTheGemOfTheClassEnds()
    {
        Scripts scripts = new();
        Subscription registered = scripts.Register("Tests", [new ScriptClass("Spinner", () => new Spinner())]);

        registered.Dispose();

        Assert.False(scripts.Create("Spinner").Ok);
    }

    // A script that does nothing.
    private sealed class Spinner : IScript;
}
