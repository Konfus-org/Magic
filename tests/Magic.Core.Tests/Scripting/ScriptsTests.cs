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

        Result<IScript> made = scripts.Make("Spinner");

        Assert.IsType<Spinner>(made.Value);
    }

    [Fact]
    public void MakeGivesANewScriptForEachCall()
    {
        Scripts scripts = new();
        using Subscription registered = scripts.Register("Tests", [new ScriptClass("Spinner", () => new Spinner())]);

        Result<IScript> first = scripts.Make("Spinner");
        Result<IScript> second = scripts.Make("Spinner");

        Assert.NotSame(first.Value, second.Value);
    }

    [Fact]
    public void MakeFailsForANameThatNoGemDeclares()
    {
        Scripts scripts = new();

        Result<IScript> made = scripts.Make("Spinner");

        Assert.False(made.Ok);
    }

    [Fact]
    public void MakeFailsAfterTheGemOfTheClassEnds()
    {
        Scripts scripts = new();
        Subscription registered = scripts.Register("Tests", [new ScriptClass("Spinner", () => new Spinner())]);

        registered.Dispose();

        Assert.False(scripts.Make("Spinner").Ok);
    }

    /// <summary>
    /// A script that does nothing.
    /// </summary>
    private sealed class Spinner : IScript;
}
