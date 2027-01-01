using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Media;
using Magic.Resources.Components;

namespace Magic.Ecs.Components;

/// <summary>
/// Reads and writes <see cref="ScriptContainer"/> as an array of scripts, each the handle of the script with its
/// values beside it, with the free slots left out.
/// </summary>
internal sealed class ScriptContainerJsonConverter(ScriptValueSets sets) : JsonConverter<ScriptContainer>
{
    public override ScriptContainer Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("A ScriptContainer is an array of scripts.");

        ScriptContainer scripts = default;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            // The slot holds keys that no one type takes, so it is read key by key.
            using JsonDocument document = JsonDocument.ParseValue(ref reader);
            JsonElement slot = document.RootElement;
            if (
                slot.ValueKind != JsonValueKind.Object
                || !slot.TryGetProperty("id", out JsonElement id)
                || !id.TryGetUInt64(out ulong asset)
            )
            {
                throw new JsonException(
                    "A script of an entity is its handle and its values: { \"id\": 3312, \"x\": 1 }."
                );
            }

            List<KeyValuePair<string, JsonElement>> held = ReadValues(slot);

            // A save took the copy of this script after it started, so its keys are the state of that copy, which Keep
            // puts in the slot as a set of its own that the sweep frees once no slot holds it. The keys of a prefab are
            // the values that the script starts with, one set that every file of equal values shares.
            AssetHandle<Script> script = new(asset);
            bool isStarted =
                slot.TryGetProperty("started", out JsonElement started) && started.ValueKind == JsonValueKind.True;
            if (!scripts.Add(script, isStarted ? ScriptValues.None : sets.AddFromFile(CollectionsMarshal.AsSpan(held))))
                throw new JsonException($"An entity has at most {ScriptContainer.Capacity} scripts, each one time.");

            if (isStarted)
                scripts.Keep(script, sets.Add(CollectionsMarshal.AsSpan(held)));
        }

        return scripts;
    }

    public override void Write(Utf8JsonWriter writer, ScriptContainer value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (ScriptSlot slot in value)
        {
            if (slot.Script == AssetHandle<Script>.None)
                continue;

            writer.WriteStartObject();
            writer.WriteNumber("id", slot.Script.Id);
            if (slot.IsStarted)
                writer.WriteBoolean("started", true);

            foreach ((string name, JsonElement held) in sets.Get(slot.Values))
            {
                writer.WritePropertyName(name);
                held.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    // The values of a slot are every key but the two that the slot itself takes.
    private static List<KeyValuePair<string, JsonElement>> ReadValues(JsonElement slot)
    {
        List<KeyValuePair<string, JsonElement>> values = [];
        foreach (JsonProperty value in slot.EnumerateObject())
        {
            if (!value.NameEquals("id") && !value.NameEquals("started"))
                values.Add(KeyValuePair.Create(value.Name, value.Value));
        }

        return values;
    }
}
