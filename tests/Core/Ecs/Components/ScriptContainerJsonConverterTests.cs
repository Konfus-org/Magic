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
    private readonly ScriptValueSets _sets = new();

    private readonly JsonDialect _json;

    public ScriptContainerJsonConverterTests() => _json = Json.Dialect.With(new ScriptContainerJsonConverter(_sets));

    [Fact]
    public void TheOtherKeysOfAScriptAreReadAsItsValues()
    {
        Result<ScriptContainer> read = _json.Read<ScriptContainer>("""[{ "id": 3, "speed": 2 }]"""u8);

        Assert.Equal("speed", Assert.Single(_sets.Get(read.Value[0].Values)).Key);
    }

    [Fact]
    public void AScriptOfAPrefabIsReadAsNotStarted()
    {
        Result<ScriptContainer> read = _json.Read<ScriptContainer>("""[{ "id": 3, "speed": 2 }]"""u8);

        Assert.False(read.Value[0].Started);
    }

    [Fact]
    public void AScriptThatASaveKeptIsReadAsStarted()
    {
        Result<ScriptContainer> read = _json.Read<ScriptContainer>("""[{ "id": 3, "started": true, "health": 1 }]"""u8);

        Assert.True(read.Value[0].Started);
    }

    [Fact]
    public void TheStartedKeyIsNotAValueOfTheScript()
    {
        Result<ScriptContainer> read = _json.Read<ScriptContainer>("""[{ "id": 3, "started": true, "health": 1 }]"""u8);

        Assert.Equal("health", Assert.Single(_sets.Get(read.Value[0].Values)).Key);
    }

    [Fact]
    public void AStartedScriptIsWrittenWithTheStartedKey()
    {
        ScriptContainer scripts = default;
        scripts.Add(new AssetHandle<Script>(3));
        scripts.Keep(new AssetHandle<Script>(3), ScriptValues.None);

        JsonElement written = _json.Write(scripts, typeof(ScriptContainer)).Value;

        Assert.True(written[0].GetProperty("started").GetBoolean());
    }

    [Fact]
    public void AScriptThatDidNotStartIsWrittenWithNoStartedKey()
    {
        ScriptContainer scripts = default;
        scripts.Add(new AssetHandle<Script>(3));

        JsonElement written = _json.Write(scripts, typeof(ScriptContainer)).Value;

        Assert.False(written[0].TryGetProperty("started", out _));
    }

    [Fact]
    public void TheValuesOfAScriptAreWrittenAsKeysBesideItsId()
    {
        ScriptContainer scripts = default;
        scripts.Add(new AssetHandle<Script>(3), _sets.Add([KeyValuePair.Create("speed", JsonElement.Parse("2"))]));

        JsonElement written = _json.Write(scripts, typeof(ScriptContainer)).Value;

        Assert.Equal(2, written[0].GetProperty("speed").GetInt32());
    }

    [Theory]
    [InlineData("""{ "id": 3 }""")]
    [InlineData("""[{ "speed": 2 }]""")]
    [InlineData("""[3]""")]
    [InlineData("""[{ "id": 3 }, { "id": 3 }]""")]
    public void AReadFailsForScriptsThatAnEntityCannotHave(string json)
    {
        Result<object> read = _json.Read(JsonElement.Parse(json), typeof(ScriptContainer));

        Assert.False(read.Ok);
    }

    [Fact]
    public void AReadWithNoRunFails()
    {
        Result<ScriptContainer> read = Json.Read<ScriptContainer>("[]"u8);

        Assert.False(read.Ok);
    }
}
