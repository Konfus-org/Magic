using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Utils;

namespace Magic.Ecs;

/// <summary>
/// Reads and writes a component held as <see cref="IComponent"/> as JSON: the id of its type and its values.
/// </summary>
/// <remarks>
/// The JSON is <c>{ "id": 7018, "values": { "position": { "x": 0, "y": 1, "z": 0 } } }</c>. The id is the id of the
/// <see cref="Media.Component"/> asset of the type, so the JSON outlives a new name of the struct. A type that no gem
/// declares fails the read. The type names a converter that refuses it, as which components there are depends on the
/// run.
/// </remarks>
internal sealed class ComponentJsonConverter(ComponentTypes types) : JsonConverter<IComponent>
{
    public override IComponent Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement json = document.RootElement;
        if (
            json.ValueKind != JsonValueKind.Object
            || !json.TryGetProperty("id", out JsonElement named)
            || !named.TryGetUInt64(out ulong id)
            || !json.TryGetProperty("values", out JsonElement values)
        )
        {
            throw new JsonException(
                "A component is an object of the id of its type and its values: { \"id\": 7018, \"values\": {} }."
            );
        }

        Result<ComponentType> declared = types.Find(id);
        if (!declared.Ok)
            throw new JsonException(declared.Error);

        return values.Deserialize(declared.Value.Type, options) as IComponent
            ?? throw new JsonException($"{declared.Value.Name}'s values are null.");
    }

    public override void Write(Utf8JsonWriter writer, IComponent value, JsonSerializerOptions options)
    {
        Result<ulong> id = types.FindId(value.GetType());
        if (!id.Ok)
            throw new JsonException(id.Error);

        writer.WriteStartObject();
        writer.WriteNumber("id", id.Value);
        writer.WritePropertyName("values");
        JsonSerializer.Serialize(writer, value, value.GetType(), options);
        writer.WriteEndObject();
    }
}
