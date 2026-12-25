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
        Tags tags = default;
        tags.Add(new Tag(5));
        tags.Add(new Tag(9));

        Result<JsonElement> written = Json.Write(tags, typeof(Tags));

        Assert.Equal("[5,9]", written.Value.GetRawText());
    }

    [Fact]
    public void TagsAreReadFromTheirIds()
    {
        Result<Tags> read = Json.Read<Tags>("[5, 9]"u8);

        Assert.True(read.Value.Has(new Tag(9)));
    }

    [Fact]
    public void AReadFailsForAValueThatIsNotAnArray()
    {
        Result<Tags> read = Json.Read<Tags>("5"u8);

        Assert.False(read.Ok);
    }
}
