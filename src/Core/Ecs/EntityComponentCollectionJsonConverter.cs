using System.Text.Json;
using System.Text.Json.Serialization;

namespace Magic.Ecs;

// Reads and writes the components of one entity as JSON: a list of the components. The JSON is [
// { "id": 7018, "values": {} } ], each component as ComponentJsonConverter writes it. So the JSON names no struct, and
// it outlives a new name of one. A component that does not fit fails the read.
internal sealed class EntityComponentCollectionJsonConverter : JsonConverter<EntityComponentCollection>
{
    public override EntityComponentCollection Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    )
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("The components of an entity are a list.");

        List<IComponent> components = [];
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            IComponent component =
                JsonSerializer.Deserialize(ref reader, options.GetTypeInfo<IComponent>())
                ?? throw new JsonException("A component is null.");
            components.Add(component);
        }

        return new EntityComponentCollection(components);
    }

    public override void Write(Utf8JsonWriter writer, EntityComponentCollection value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (IComponent component in value)
        {
            JsonSerializer.Serialize(writer, component, options.GetTypeInfo<IComponent>());
        }

        writer.WriteEndArray();
    }
}
