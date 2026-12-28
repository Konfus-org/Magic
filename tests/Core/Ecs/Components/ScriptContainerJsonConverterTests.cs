using System.Text.Json;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The scripts of an entity in a file: an array of the id of each script with its values.
/// </summary>
public sealed class ScriptContainerJsonConverterTests
{
    [Fact]
    public void TheOtherKeysOfAScriptAreReadAsItsValues()
    {
        (ScriptValueSets sets, JsonDialect json) = CreateDialect();

        Result<ScriptContainer> read = json.Read<ScriptContainer>("""[{ "id": 3, "speed": 2 }]"""u8);

        Assert.Equal("speed", Assert.Single(sets.Get(read.Value[0].Values)).Key);
    }

    [Fact]
    public void AScriptOfAPrefabIsReadAsNotStarted()
    {
        (_, JsonDialect json) = CreateDialect();

        Result<ScriptContainer> read = json.Read<ScriptContainer>("""[{ "id": 3, "speed": 2 }]"""u8);

        Assert.False(read.Value[0].IsStarted);
    }

    [Fact]
    public void AScriptThatASaveKeptIsReadAsStarted()
    {
        (_, JsonDialect json) = CreateDialect();

        Result<ScriptContainer> read = json.Read<ScriptContainer>("""[{ "id": 3, "started": true, "health": 1 }]"""u8);

        Assert.True(read.Value[0].IsStarted);
    }

    [Fact]
    public void TheStartedKeyIsNotAValueOfTheScript()
    {
        (ScriptValueSets sets, JsonDialect json) = CreateDialect();

        Result<ScriptContainer> read = json.Read<ScriptContainer>("""[{ "id": 3, "started": true, "health": 1 }]"""u8);

        Assert.Equal("health", Assert.Single(sets.Get(read.Value[0].Values)).Key);
    }

    [Fact]
    public void AStartedScriptIsWrittenWithTheStartedKey()
    {
        (_, JsonDialect json) = CreateDialect();
        ScriptContainer scripts = default;
        scripts.Add(new AssetHandle<Script>(3));
        scripts.Keep(new AssetHandle<Script>(3), ScriptValues.None);

        JsonElement written = json.Write(scripts, typeof(ScriptContainer)).Value;

        Assert.True(written[0].GetProperty("started").GetBoolean());
    }

    [Fact]
    public void AScriptThatDidNotStartIsWrittenWithNoStartedKey()
    {
        (_, JsonDialect json) = CreateDialect();
        ScriptContainer scripts = default;
        scripts.Add(new AssetHandle<Script>(3));

        JsonElement written = json.Write(scripts, typeof(ScriptContainer)).Value;

        Assert.False(written[0].TryGetProperty("started", out _));
    }

    [Fact]
    public void TheValuesOfAScriptAreWrittenAsKeysBesideItsId()
    {
        (ScriptValueSets sets, JsonDialect json) = CreateDialect();
        ScriptContainer scripts = default;
        scripts.Add(
            new AssetHandle<Script>(3),
            sets.AddFromFile([KeyValuePair.Create("speed", JsonElement.Parse("2"))])
        );

        JsonElement written = json.Write(scripts, typeof(ScriptContainer)).Value;

        Assert.Equal(2, written[0].GetProperty("speed").GetInt32());
    }

    [Theory]
    [InlineData("""{ "id": 3 }""")]
    [InlineData("""[{ "speed": 2 }]""")]
    [InlineData("""[3]""")]
    [InlineData("""[{ "id": 3 }, { "id": 3 }]""")]
    public void AReadFailsForScriptsThatAnEntityCannotHave(string json)
    {
        (_, JsonDialect dialect) = CreateDialect();

        Result<object> read = dialect.Read(JsonElement.Parse(json), typeof(ScriptContainer));

        Assert.False(read.Ok);
    }

    [Fact]
    public void AReadWithNoRunFails()
    {
        JsonDialect json = JsonDialect.CreateCore();

        Result<ScriptContainer> read = json.Read<ScriptContainer>("[]"u8);

        Assert.False(read.Ok);
    }

    // A new store, and the dialect that reads and writes its sets.
    private static (ScriptValueSets Sets, JsonDialect Json) CreateDialect()
    {
        ScriptValueSets sets = new();

        return (
            sets,
            new JsonDialect(
                Registration.Core.Given.Contexts,
                new HandleRecords(),
                new ScriptContainerJsonConverter(sets)
            )
        );
    }
}
