using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Media;

namespace Magic.Ecs.Components;

internal sealed class MaterialOverridesJsonConverter : JsonConverter<MaterialOverrides>
{
    public override MaterialOverrides Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("Material overrides are an object of params by name.");

        MaterialOverrides overrides = default;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            string name = reader.GetString() ?? throw new JsonException("A material param has no name.");
            reader.Read();
            MaterialParam param =
                JsonSerializer.Deserialize<MaterialParam>(ref reader, options)
                ?? throw new JsonException($"The material param {name} is null.");
            try
            {
                overrides[name] = param;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // A name that does not fit, or a param past the limit: the file is wrong, so its read fails.
                throw new JsonException(ex.Message, ex);
            }
        }

        return overrides;
    }

    public override void Write(Utf8JsonWriter writer, MaterialOverrides value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach ((string name, MaterialParam param) in value.Params)
        {
            writer.WritePropertyName(name);
            JsonSerializer.Serialize(writer, param, options);
        }

        writer.WriteEndObject();
    }
}
