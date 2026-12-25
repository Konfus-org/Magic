using System.Text.Json;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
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
        Result<ScriptContainer> read = Json.Read<ScriptContainer>("""[{ "id": 3, "speed": 2 }]"""u8);

        Assert.Equal("speed", Assert.Single(read.Value[0].Values.All).Key);
    }

    [Fact]
    public void AScriptOfAPrefabIsReadAsNotStarted()
    {
        Result<ScriptContainer> read = Json.Read<ScriptContainer>("""[{ "id": 3, "speed": 2 }]"""u8);

        Assert.False(read.Value[0].Started);
    }

    [Fact]
    public void AScriptThatASaveKeptIsReadAsStarted()
    {
        Result<ScriptContainer> read = Json.Read<ScriptContainer>("""[{ "id": 3, "started": true, "health": 1 }]"""u8);

        Assert.True(read.Value[0].Started);
    }

    [Fact]
    public void TheStartedKeyIsNotAValueOfTheScript()
    {
        Result<ScriptContainer> read = Json.Read<ScriptContainer>("""[{ "id": 3, "started": true, "health": 1 }]"""u8);

        Assert.Equal("health", Assert.Single(read.Value[0].Values.All).Key);
    }

    [Fact]
    public void AStartedScriptIsWrittenWithTheStartedKey()
    {
        ScriptContainer scripts = default;
        scripts.Add(new AssetHandle<Script>(3));
        scripts.Keep(new AssetHandle<Script>(3), []);

        JsonElement written = Json.Write(scripts, typeof(ScriptContainer)).Value;

        Assert.True(written[0].GetProperty("started").GetBoolean());
    }

    [Fact]
    public void AScriptThatDidNotStartIsWrittenWithNoStartedKey()
    {
        ScriptContainer scripts = default;
        scripts.Add(new AssetHandle<Script>(3));

        JsonElement written = Json.Write(scripts, typeof(ScriptContainer)).Value;

        Assert.False(written[0].TryGetProperty("started", out _));
    }

    [Fact]
    public void TheValuesOfAScriptAreWrittenAsKeysBesideItsId()
    {
        ScriptContainer scripts = default;
        scripts.Add(
            new AssetHandle<Script>(3),
            ScriptValues.Of([KeyValuePair.Create("speed", JsonElement.Parse("2"))])
        );

        JsonElement written = Json.Write(scripts, typeof(ScriptContainer)).Value;

        Assert.Equal(2, written[0].GetProperty("speed").GetInt32());
    }

    [Theory]
    [InlineData("""{ "id": 3 }""")]
    [InlineData("""[{ "speed": 2 }]""")]
    [InlineData("""[3]""")]
    [InlineData("""[{ "id": 3 }, { "id": 3 }]""")]
    public void AReadFailsForScriptsThatAnEntityCannotHave(string json)
    {
        Result<object> read = Json.Read(JsonElement.Parse(json), typeof(ScriptContainer));

        Assert.False(read.Ok);
    }
}
