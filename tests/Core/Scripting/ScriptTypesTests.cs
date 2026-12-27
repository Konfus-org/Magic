using Magic.Scripting;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Scripting;

/// <summary>
/// The script types that the gems of a run declare, found by name.
/// </summary>
public sealed class ScriptTypesTests
{
    [Fact]
    public void FindGivesTheScriptTypeWithTheName()
    {
        ScriptTypes types = new();
        using Subscription registered = types.Register("Tests", [new ScriptType("Spinner", () => new Spinner())]);

        Result<ScriptType> found = types.Find("Spinner");

        Assert.IsType<Spinner>(found.Value?.Create());
    }

    [Fact]
    public void CreateGivesANewScriptForEachCall()
    {
        ScriptTypes types = new();
        using Subscription registered = types.Register("Tests", [new ScriptType("Spinner", () => new Spinner())]);

        ScriptType type =
            types.Find("Spinner").Value ?? throw new InvalidOperationException("The test declares the spinner.");

        IScript first = type.Create();
        IScript second = type.Create();

        Assert.NotSame(first, second);
    }

    [Fact]
    public void FindFailsForANameThatNoGemDeclares()
    {
        ScriptTypes types = new();

        Result<ScriptType> found = types.Find("Spinner");

        Assert.False(found.Ok);
    }

    [Fact]
    public void FindFailsAfterTheGemOfTheTypeEnds()
    {
        ScriptTypes types = new();
        Subscription registered = types.Register("Tests", [new ScriptType("Spinner", () => new Spinner())]);

        registered.Dispose();

        Assert.False(types.Find("Spinner").Ok);
    }

    private sealed class Spinner : IScript;
}
