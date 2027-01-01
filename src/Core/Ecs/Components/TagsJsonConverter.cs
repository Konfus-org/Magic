using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Resources.Components;

namespace Magic.Ecs.Components;

/// <summary>
/// Reads and writes the tags of an entity as JSON: an array of their ids, as a saved world holds them.
/// </summary>
/// <remarks>
/// The serializer has no form for an inline array. The tags after <see cref="Tags.Capacity"/> are left out.
/// </remarks>
internal sealed class TagsJsonConverter : JsonConverter<Tags>
{
    public override Tags Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("Tags are an array of ids.");

        Tags tags = default;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            tags.Add(new Tag(reader.GetInt32()));
        }

        return tags;
    }

    public override void Write(Utf8JsonWriter writer, Tags value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (Tag tag in value)
        {
            if (tag.IsValid)
                writer.WriteNumberValue(tag.Id);
        }

        writer.WriteEndArray();
    }
}
