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
internal sealed class SavedComponentsJsonConverter(JsonFormat json, Log log)
    : JsonConverter<IReadOnlyDictionary<string, IComponent>>
{
    // The types with an error in the log.
    private readonly HashSet<string> _logged = [with(StringComparer.Ordinal)];

    public override IReadOnlyDictionary<string, IComponent> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    )
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("The components of an entity are an object, each by the name of its type.");

        Dictionary<string, IComponent> components = [];
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            string type = reader.GetString() ?? string.Empty;
            reader.Read();
            Result<object> component = json.Read(JsonElement.ParseValue(ref reader), typeof(IComponent));
            if (component.Ok)
                components[component.Value.GetType().Name] = (IComponent)component.Value;
            else if (_logged.Add(type))
                log.Error($"Each {type} that does not fit its type is left out of the save: {component.Error}");
        }

        return components;
    }

    public override void Write(
        Utf8JsonWriter writer,
        IReadOnlyDictionary<string, IComponent> value,
        JsonSerializerOptions options
    ) => throw new NotSupportedException("A save is written with the format alone.");
}
