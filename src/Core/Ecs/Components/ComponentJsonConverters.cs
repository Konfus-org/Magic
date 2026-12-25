using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Files;
using Magic.Media;

namespace Magic.Ecs.Components;

/// <summary>
/// Refuses a type that only a run can read and write, so that code with no run cannot lose a value.
/// </summary>
/// <remarks>
/// It is a type whose value is only the number of what the run holds, or <see cref="IComponent"/>, whose types the
/// gems of the run declare. The type names this converter. The <see cref="JsonDialect"/> of a run has the converter
/// that reads and writes it.
/// </remarks>
internal sealed class RunOnlyJsonConverter<T> : JsonConverter<T>
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw CreateRefusal();

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => throw CreateRefusal();

    private static NotSupportedException CreateRefusal() =>
        new($"A {typeof(T).Name} is read and written only with the {nameof(JsonDialect)} that the run provides.");
}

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

/// <summary>
/// Reads and writes the material set of a renderer as JSON, as the array of <see cref="MaterialSlotsJsonConverter"/>.
/// </summary>
/// <remarks>
/// The run keeps each set that it reads.
/// </remarks>
internal sealed class MaterialSetJsonConverter(MaterialSets sets) : JsonConverter<MaterialSet>
{
    public override MaterialSet Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        MaterialSlots slots = JsonSerializer.Deserialize<MaterialSlots>(ref reader, options);

        return sets.AddFromFile(slots);
    }

    public override void Write(Utf8JsonWriter writer, MaterialSet value, JsonSerializerOptions options)
    {
        MaterialSlots slots = default;
        sets.Get(value).AsSpan().CopyTo(slots);
        JsonSerializer.Serialize(writer, slots, options);
    }
}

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
            if (!scripts.Add(script, isStarted ? ScriptValues.None : sets.Add(CollectionsMarshal.AsSpan(held))))
                throw new JsonException($"An entity has at most {ScriptContainer.Capacity} scripts, each one time.");

            if (isStarted)
                scripts.Keep(script, sets.AddState(CollectionsMarshal.AsSpan(held)));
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
            if (slot.Started)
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
