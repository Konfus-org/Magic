using System.Collections.Immutable;
using System.Text.Json;
using Magic.Ecs.Components;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The values of one script of an entity, kept as sets that slots can share.
/// </summary>
/// <remarks>
/// A file of equal values gives one set. The state that a save kept is a set of its own, which is freed when no slot
/// holds it.
/// </remarks>
public sealed class ScriptValuesTests
{
    [Fact]
    public void OfGivesNoneForNoValues()
    {
        ScriptValues values = ScriptValues.Of([]);

        Assert.Equal(ScriptValues.None, values);
    }

    [Fact]
    public void OfGivesOneSetForEqualValues()
    {
        ScriptValues first = ScriptValues.Of([CreateValue("speed", "1")]);

        ScriptValues second = ScriptValues.Of([CreateValue("speed", "1")]);

        Assert.Equal(first, second);
    }

    [Fact]
    public void OfGivesAnotherSetForOtherValues()
    {
        ScriptValues first = ScriptValues.Of([CreateValue("speed", "1")]);

        ScriptValues second = ScriptValues.Of([CreateValue("speed", "2")]);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AllGivesTheValuesOfTheSet()
    {
        ScriptValues values = ScriptValues.Of([CreateValue("reach", "7")]);

        ImmutableArray<KeyValuePair<string, JsonElement>> all = values.All;

        KeyValuePair<string, JsonElement> held = Assert.Single(all);
        Assert.Equal(("reach", 7), (held.Key, held.Value.GetInt32()));
    }

    [Fact]
    public void TheValuesOutliveTheDocumentThatReadThem()
    {
        JsonDocument document = JsonDocument.Parse("""{ "depth": 9 }""");
        ScriptValues values = ScriptValues.Of([
            KeyValuePair.Create("depth", document.RootElement.GetProperty("depth")),
        ]);

        document.Dispose();

        Assert.Equal(9, values.All[0].Value.GetInt32());
    }

    [Fact]
    public void TheStateOfASaveThatNoSlotHoldsIsFreed()
    {
        ScriptValues state = ScriptValues.OfSave([CreateValue("health", "3")]);

        ScriptValues.FreeUnheld(new HashSet<ScriptValues>());

        Assert.Empty(state.All);
    }

    [Fact]
    public void TheStateOfASaveThatASlotHoldsStays()
    {
        ScriptValues state = ScriptValues.OfSave([CreateValue("health", "4")]);

        ScriptValues.FreeUnheld(new HashSet<ScriptValues> { state });

        Assert.Single(state.All);
    }

    [Fact]
    public void TheValuesOfAFileStayWhenTheStatesOfTheSavesAreFreed()
    {
        ScriptValues values = ScriptValues.Of([CreateValue("width", "5")]);

        ScriptValues.FreeUnheld(new HashSet<ScriptValues>());

        Assert.Single(values.All);
    }

    [Fact]
    public void TwoSavesOfEqualStateGetASetEach()
    {
        ScriptValues first = ScriptValues.OfSave([CreateValue("health", "6")]);

        ScriptValues second = ScriptValues.OfSave([CreateValue("health", "6")]);

        Assert.NotEqual(first, second);
    }

    private static KeyValuePair<string, JsonElement> CreateValue(string name, string json) =>
        KeyValuePair.Create(name, JsonElement.Parse(json));
}
