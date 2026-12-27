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
    [Fact]
    public void AddFromFileGivesNoneForNoValues()
    {
        ScriptValueSets sets = new();

        ScriptValues values = sets.AddFromFile([]);

        Assert.Equal(ScriptValues.None, values);
    }

    [Fact]
    public void AddFromFileGivesOneSetForEqualValues()
    {
        ScriptValueSets sets = new();
        ScriptValues first = sets.AddFromFile([CreateValue("speed", "1")]);

        ScriptValues second = sets.AddFromFile([CreateValue("speed", "1")]);

        Assert.Equal(first, second);
    }

    [Fact]
    public void AddFromFileGivesAnotherSetForOtherValues()
    {
        ScriptValueSets sets = new();
        ScriptValues first = sets.AddFromFile([CreateValue("speed", "1")]);

        ScriptValues second = sets.AddFromFile([CreateValue("speed", "2")]);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void GetGivesTheValuesOfTheSet()
    {
        ScriptValueSets sets = new();
        ScriptValues values = sets.AddFromFile([CreateValue("reach", "7")]);

        ImmutableArray<KeyValuePair<string, JsonElement>> read = sets.Get(values);

        KeyValuePair<string, JsonElement> held = Assert.Single(read);
        Assert.Equal(("reach", 7), (held.Key, held.Value.GetInt32()));
    }

    [Fact]
    public void TheValuesOutliveTheDocumentThatReadThem()
    {
        ScriptValueSets sets = new();
        JsonDocument document = JsonDocument.Parse("""{ "depth": 9 }""");
        ScriptValues values = sets.AddFromFile([
            KeyValuePair.Create("depth", document.RootElement.GetProperty("depth")),
        ]);

        document.Dispose();

        Assert.Equal(9, sets.Get(values)[0].Value.GetInt32());
    }

    [Fact]
    public void TheStateOfASaveThatNoSlotHoldsIsFreed()
    {
        ScriptValueSets sets = new();
        ScriptValues state = sets.Add([CreateValue("health", "3")]);

        sets.FreeUnheld(new HashSet<ScriptValues>());

        Assert.Empty(sets.Get(state));
    }

    [Fact]
    public void TheStateOfASaveThatASlotHoldsStays()
    {
        ScriptValueSets sets = new();
        ScriptValues state = sets.Add([CreateValue("health", "4")]);

        sets.FreeUnheld(new HashSet<ScriptValues> { state });

        Assert.Single(sets.Get(state));
    }

    [Fact]
    public void TheValuesOfAFileStayWhenTheStatesOfTheSavesAreFreed()
    {
        ScriptValueSets sets = new();
        ScriptValues values = sets.AddFromFile([CreateValue("width", "5")]);

        sets.FreeUnheld(new HashSet<ScriptValues>());

        Assert.Single(sets.Get(values));
    }

    [Fact]
    public void TwoSavesOfEqualStateGetASetEach()
    {
        ScriptValueSets sets = new();
        ScriptValues first = sets.Add([CreateValue("health", "6")]);

        ScriptValues second = sets.Add([CreateValue("health", "6")]);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void TwoRunsShareNoValues()
    {
        using TestRun first = new();
        using TestRun second = new();
        ScriptValues values = first.Get<World>().ScriptValueSets.AddFromFile([CreateValue("speed", "1")]);

        ImmutableArray<KeyValuePair<string, JsonElement>> held = second.Get<World>().ScriptValueSets.Get(values);

        Assert.Empty(held);
    }

    private static KeyValuePair<string, JsonElement> CreateValue(string name, string json) =>
        KeyValuePair.Create(name, JsonElement.Parse(json));
}
