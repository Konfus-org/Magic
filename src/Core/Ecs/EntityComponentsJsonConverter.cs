using System.Text.Json;
using System.Text.Json.Serialization;

namespace Magic.Ecs;

// Reads and writes the components of one entity as JSON: a list of the components. The JSON is [
// { "id": 7018, "values": {} } ], each component as ComponentJsonConverter writes it. So the JSON names no struct, and
// it outlives a new name of one. A component that does not fit fails the read.
internal sealed class EntityComponentsJsonConverter : JsonConverter<EntityComponents>
{
    public override EntityComponents Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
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

        return new EntityComponents(components);
    }

    public override void Write(Utf8JsonWriter writer, EntityComponents value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (IComponent component in value.All)
        {
            JsonSerializer.Serialize(writer, component, options.GetTypeInfo<IComponent>());
        }

        writer.WriteEndArray();
    }
}
