using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Media;
using Magic.Resources.Components;

namespace Magic.Ecs.Components;

/// <summary>
/// Reads and writes material slots as JSON: an array of instances by slot, in the order of the component.
/// </summary>
/// <remarks>
/// A prefab lists the materials of a model in the order that its meshes name them. The empty slots after the last
/// filled slot are left out.
/// </remarks>
internal sealed class MaterialSlotsJsonConverter : JsonConverter<MaterialSlots>
{
    public override MaterialSlots Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException(
                "Material slots are an array: a material's handle each, or its handle and overrides."
            );
        }

        MaterialSlots slots = default;
        int slot = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (slot == MaterialSlots.Capacity)
                throw new JsonException($"Material slots are at most {MaterialSlots.Capacity}.");

            // A slot is its material's handle alone, or an object of its handle and overrides.
            JsonElement element = JsonSerializer.Deserialize<JsonElement>(ref reader, options);
            JsonElement handle = element.TryGetProperty("handle", out JsonElement held) ? held : element;
            slots[slot++] = new MaterialInstance
            {
                Handle = handle.Deserialize<AssetHandle<Material>>(options),
                Overrides = element.TryGetProperty("overrides", out JsonElement overrides)
                    ? overrides.Deserialize<MaterialOverrides>(options)
                    : default,
            };
        }

        return slots;
    }

    public override void Write(Utf8JsonWriter writer, MaterialSlots value, JsonSerializerOptions options)
    {
        int count = MaterialSlots.Capacity;
        while (count > 0 && value[count - 1].Handle == AssetHandle<Material>.None)
        {
            count--;
        }

        writer.WriteStartArray();
        for (int i = 0; i < count; i++)
        {
            // A slot that sets no params is its material's handle alone.
            MaterialInstance instance = value[i];
            if (instance.Overrides.Params.IsEmpty)
            {
                JsonSerializer.Serialize(writer, instance.Handle, options);

                continue;
            }

            writer.WriteStartObject();
            writer.WritePropertyName("handle");
            JsonSerializer.Serialize(writer, instance.Handle, options);
            writer.WritePropertyName("overrides");
            JsonSerializer.Serialize(writer, instance.Overrides, options);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
