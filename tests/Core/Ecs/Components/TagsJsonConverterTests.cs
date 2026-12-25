using System.Text.Json;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The tags of an entity in a file: an array of the ids of the tags.
/// </summary>
public sealed class TagsJsonConverterTests
{
    [Fact]
    public void TagsAreWrittenAsTheIdsOfTheTagsHeld()
    {
        JsonDialect json = JsonDialect.CreateCore();
        Tags tags = default;
        tags.Add(new Tag(5));
        tags.Add(new Tag(9));

        Result<JsonElement> written = json.Write(tags, typeof(Tags));

        Assert.Equal("[5,9]", written.Value.GetRawText());
    }

    [Fact]
    public void TagsAreReadFromTheirIds()
    {
        JsonDialect json = JsonDialect.CreateCore();

        Result<Tags> read = json.Read<Tags>("[5, 9]"u8);

        Assert.True(read.Value.Has(new Tag(9)));
    }

    [Fact]
    public void AReadFailsForAValueThatIsNotAnArray()
    {
        JsonDialect json = JsonDialect.CreateCore();

        Result<Tags> read = json.Read<Tags>("5"u8);

        Assert.False(read.Ok);
    }
}
