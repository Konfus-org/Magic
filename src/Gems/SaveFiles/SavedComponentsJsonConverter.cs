using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Files;
using Magic.Utils;

namespace Magic.SaveFiles;

/// <summary>
/// Reads the components of each entity of one save, and leaves out those that do not fit their types.
/// </summary>
/// <remarks>
/// The code of a gem can change between a save and its read: a field goes or gets another type, or no gem declares the
/// component type any more. One such component must not cost the player the rest of the world, so the entity goes
/// without it, as an entity of a prefab file does. The log gets one error for each type, not one for each entity.
/// </remarks>
internal sealed class SavedComponentsJsonConverter(JsonFormat json, ComponentTypes types, Log log)
    : JsonConverter<IReadOnlyDictionary<Type, IComponent>>
{
    // The ids of the types with an error in the log.
    private readonly HashSet<ulong> _logged = [];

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
            JsonElement saved = JsonElement.ParseValue(ref reader);
            Result<object> component = json.Read(saved, typeof(IComponent));
            if (component.Ok)
                components[component.Value.GetType()] = (IComponent)component.Value;
            else
                LogMisfit(saved, component.Error);
        }

        return components;
    }

    public override void Write(
        Utf8JsonWriter writer,
        IReadOnlyDictionary<Type, IComponent> value,
        JsonSerializerOptions options
    ) => throw new NotSupportedException("A save is written with the format alone.");

    // One error for each type: by its name when a gem still declares it, else by its id.
    private void LogMisfit(JsonElement saved, string error)
    {
        ulong id =
            saved.ValueKind == JsonValueKind.Object
            && saved.TryGetProperty("id", out JsonElement named)
            && named.TryGetUInt64(out ulong read)
                ? read
                : 0;
        if (!_logged.Add(id))
            return;

        string type = types.Find(id) is { Ok: true, Value: { } declared } ? declared.Name : $"component {id}";
        log.Error($"Each {type} that does not fit its type is left out of the save: {error}");
    }
}
