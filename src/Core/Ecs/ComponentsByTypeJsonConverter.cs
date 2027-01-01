using System.Text.Json;
using System.Text.Json.Serialization;

namespace Magic.Ecs;

/// <summary>
/// Reads and writes the components of one entity, held by their types, as JSON: a list of the components.
/// </summary>
/// <remarks>
/// The JSON is <c>[ { "id": 7018, "values": {} } ]</c>, each component as <see cref="ComponentJsonConverter"/> writes
/// it. So the JSON names no struct, and it outlives a new name of one. A component that does not fit fails the read.
/// </remarks>
internal sealed class ComponentsByTypeJsonConverter : JsonConverter<IReadOnlyDictionary<Type, IComponent>>
{
    public override IReadOnlyDictionary<Type, IComponent> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    )
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("The components of an entity are a list.");

        Dictionary<Type, IComponent> components = [];
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            IComponent component =
                JsonSerializer.Deserialize(ref reader, options.GetTypeInfo<IComponent>())
                ?? throw new JsonException("A component is null.");
            components[component.GetType()] = component;
        }

        return components;
    }

    public override void Write(
        Utf8JsonWriter writer,
        IReadOnlyDictionary<Type, IComponent> value,
        JsonSerializerOptions options
    )
    {
        writer.WriteStartArray();
        foreach (IComponent component in value.Values)
        {
            JsonSerializer.Serialize(writer, component, options.GetTypeInfo<IComponent>());
        }

        writer.WriteEndArray();
    }
}
