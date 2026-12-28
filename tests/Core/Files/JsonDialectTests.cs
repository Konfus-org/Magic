using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Files;

/// <summary>
/// How the files of Magic write their values in JSON.
/// </summary>
public sealed class JsonDialectTests
{
    [Fact]
    public void AFileThatStartsWithAByteOrderMarkIsRead()
    {
        using TestRun run = new();
        byte[] file = [.. Encoding.UTF8.Preamble, .. """{"keys":[{"at":1,"value":2}]}"""u8];

        Result<Curve> read = run.Get<JsonDialect>().Read<Curve>(file);

        Assert.Equal([new CurveKey(1, 2)], read.Value?.Keys);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("""{"kyes":[]}""")]
    public void TextThatIsNotTheTypeFails(string text)
    {
        using TestRun run = new();

        Result<Curve> read = run.Get<JsonDialect>().Read<Curve>(Encoding.UTF8.GetBytes(text));

        Assert.False(read.Ok);
    }

    [Fact]
    public void AWriteWithoutTheDefaultsHasOnlyTheChangedMembers()
    {
        using TestRun run = new();
        Camera camera = new() { Near = 0.25f };

        Result<JsonElement> written = run.Get<JsonDialect>().Write(camera, typeof(Camera), includesDefaults: false);

        Assert.Equal("""{"near":0.25}""", written.Value.GetRawText());
    }

    [Fact]
    public void AWriteWithTheDefaultsHasAMemberThatHoldsItsDefault()
    {
        using TestRun run = new();
        Curve curve = new() { Keys = [] };

        Result<JsonElement> written = run.Get<JsonDialect>().Write(curve, typeof(Curve), includesDefaults: true);

        Assert.Equal("""{"keys":[]}""", written.Value.GetRawText());
    }

    [Fact]
    public void AChoiceIsWrittenInSnakeCase()
    {
        using TestRun run = new();

        Result<JsonNode?> written = run.Get<JsonDialect>().WriteNode(ScreenSection.TopLeft, typeof(ScreenSection));

        Assert.Equal("top_left", (string?)written.Value);
    }

    [Fact]
    public void ATypeThatNoGemDeclaresHasNoJsonType()
    {
        using TestRun run = new();

        Result<JsonTypeInfo> found = run.Get<JsonDialect>().FindJsonType(typeof(JsonDialectTests));

        Assert.False(found.Ok);
    }
}
