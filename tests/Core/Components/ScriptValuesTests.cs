using System.Text.Json;
using Magic.Ecs.Components;
using Xunit;

namespace Magic.Tests.Components;

/// <summary>
/// The values of one script of an entity: one set for each file of equal values, and a set of its own for the state
/// that a save kept, which is freed when no slot holds it.
/// </summary>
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
        ScriptValues first = ScriptValues.Of([Value("speed", "1")]);

        ScriptValues second = ScriptValues.Of([Value("speed", "1")]);

        Assert.Equal(first, second);
    }

    [Fact]
    public void OfGivesAnotherSetForOtherValues()
    {
        ScriptValues first = ScriptValues.Of([Value("speed", "1")]);

        ScriptValues second = ScriptValues.Of([Value("speed", "2")]);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AllGivesTheValuesOfTheSet()
    {
        ScriptValues values = ScriptValues.Of([Value("reach", "7")]);

        KeyValuePair<string, JsonElement> held = Assert.Single(values.All);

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
        ScriptValues state = ScriptValues.OfSave([Value("health", "3")]);

        ScriptValues.FreeUnheld(new HashSet<ScriptValues>());

        Assert.Empty(state.All);
    }

    [Fact]
    public void TheStateOfASaveThatASlotHoldsStays()
    {
        ScriptValues state = ScriptValues.OfSave([Value("health", "4")]);

        ScriptValues.FreeUnheld(new HashSet<ScriptValues> { state });

        Assert.Single(state.All);
    }

    [Fact]
    public void TheValuesOfAFileStayWhenTheStatesOfTheSavesAreFreed()
    {
        ScriptValues values = ScriptValues.Of([Value("width", "5")]);

        ScriptValues.FreeUnheld(new HashSet<ScriptValues>());

        Assert.Single(values.All);
    }

    [Fact]
    public void TwoSavesOfEqualStateGetASetEach()
    {
        ScriptValues first = ScriptValues.OfSave([Value("health", "6")]);

        ScriptValues second = ScriptValues.OfSave([Value("health", "6")]);

        Assert.NotEqual(first, second);
    }

    private static KeyValuePair<string, JsonElement> Value(string name, string json) =>
        KeyValuePair.Create(name, JsonElement.Parse(json));
}
