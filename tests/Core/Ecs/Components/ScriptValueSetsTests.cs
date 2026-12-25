using System.Collections.Immutable;
using System.Text.Json;
using Magic.Ecs.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The values of one script of an entity, kept as sets that slots can share.
/// </summary>
/// <remarks>
/// A file of equal values gives one set. The state that a save kept is a set of its own, which is freed when no slot
/// holds it.
/// </remarks>
public sealed class ScriptValueSetsTests
{
    private readonly ScriptValueSets _sets = new();

    [Fact]
    public void AddGivesNoneForNoValues()
    {
        ScriptValues values = _sets.Add([]);

        Assert.Equal(ScriptValues.None, values);
    }

    [Fact]
    public void AddGivesOneSetForEqualValues()
    {
        ScriptValues first = _sets.Add([CreateValue("speed", "1")]);

        ScriptValues second = _sets.Add([CreateValue("speed", "1")]);

        Assert.Equal(first, second);
    }

    [Fact]
    public void AddGivesAnotherSetForOtherValues()
    {
        ScriptValues first = _sets.Add([CreateValue("speed", "1")]);

        ScriptValues second = _sets.Add([CreateValue("speed", "2")]);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AllGivesTheValuesOfTheSet()
    {
        ScriptValues values = _sets.Add([CreateValue("reach", "7")]);

        ImmutableArray<KeyValuePair<string, JsonElement>> all = _sets.Get(values);

        KeyValuePair<string, JsonElement> held = Assert.Single(all);
        Assert.Equal(("reach", 7), (held.Key, held.Value.GetInt32()));
    }

    [Fact]
    public void TheValuesOutliveTheDocumentThatReadThem()
    {
        JsonDocument document = JsonDocument.Parse("""{ "depth": 9 }""");
        ScriptValues values = _sets.Add([KeyValuePair.Create("depth", document.RootElement.GetProperty("depth"))]);

        document.Dispose();

        Assert.Equal(9, _sets.Get(values)[0].Value.GetInt32());
    }

    [Fact]
    public void TheStateOfASaveThatNoSlotHoldsIsFreed()
    {
        ScriptValues state = _sets.AddState([CreateValue("health", "3")]);

        _sets.FreeUnheld(new HashSet<ScriptValues>());

        Assert.Empty(_sets.Get(state));
    }

    [Fact]
    public void TheStateOfASaveThatASlotHoldsStays()
    {
        ScriptValues state = _sets.AddState([CreateValue("health", "4")]);

        _sets.FreeUnheld(new HashSet<ScriptValues> { state });

        Assert.Single(_sets.Get(state));
    }

    [Fact]
    public void TheValuesOfAFileStayWhenTheStatesOfTheSavesAreFreed()
    {
        ScriptValues values = _sets.Add([CreateValue("width", "5")]);

        _sets.FreeUnheld(new HashSet<ScriptValues>());

        Assert.Single(_sets.Get(values));
    }

    [Fact]
    public void TwoSavesOfEqualStateGetASetEach()
    {
        ScriptValues first = _sets.AddState([CreateValue("health", "6")]);

        ScriptValues second = _sets.AddState([CreateValue("health", "6")]);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void TwoRunsShareNoValues()
    {
        using TestRun first = new();
        using TestRun second = new();
        ScriptValues values = first.Get<World>().ScriptValueSets.Add([CreateValue("speed", "1")]);

        ImmutableArray<KeyValuePair<string, JsonElement>> held = second.Get<World>().ScriptValueSets.Get(values);

        Assert.Empty(held);
    }

    private static KeyValuePair<string, JsonElement> CreateValue(string name, string json) =>
        KeyValuePair.Create(name, JsonElement.Parse(json));
}
