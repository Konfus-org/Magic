using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Files;
using Magic.Media;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>query components</c>: prints each component type that the run knows, with each field's name, type and default
/// value.
/// </summary>
/// <remarks>
/// The domain query writes only what differs from a default, as a prefab file does, so a tool reads the defaults
/// from here instead of holding a copy of them. The types are Magic's own and each loaded gem's.
/// </remarks>
internal static class ComponentsQuery
{
    /// <summary>
    /// <c>query components</c>, which prints what <see cref="Describe"/> gives.
    /// </summary>
    internal static Command CreateCommand(JsonDialect json, ComponentDefinitions definitions, Log log) =>
        new(
            "query components",
            "Prints each component type that the run knows, and the material types, with each field's name, type and default value",
            _ => Result.Success<JsonObject?>(Describe(json, definitions, log))
        );

    private static JsonObject Describe(JsonDialect json, ComponentDefinitions definitions, Log log) =>
        new()
        {
            ["components"] = DescribeTypes(json, definitions.All.Select(component => component.Type), log),
            ["assets"] = DescribeTypes(json, [typeof(Material), typeof(MaterialParam)], log),
        };

    // Each type of types: its name, and each field that a file can set.
    private static JsonArray DescribeTypes(JsonDialect json, IEnumerable<Type> types, Log log)
    {
        JsonArray described = [];
        foreach (Type type in types)
        {
            // What each field holds before anything sets one: a new instance, written with every value.
            Result<JsonTypeInfo> jsonType = json.FindJsonType(type);
            Result<JsonNode?> written = jsonType switch
            {
                { Ok: false } => Result.Failure(jsonType.Error),
                { Value.CreateObject: { } create } => json.WriteNode(create(), type),
                _ => Result.Failure($"a {type.Name} cannot be made without values."),
            };
            if (!written.Ok)
            {
                log.Info($"{type.Name} is left out: {written.Error}");

                continue;
            }

            JsonNode? defaults = written.Value;
            JsonObject held = new() { ["type"] = type.Name, ["default"] = defaults?.DeepClone() };
            if (defaults is JsonObject fields && jsonType is { Ok: true, Value: { } members })
                held["fields"] = DescribeFields(members, fields);

            described.Add(held);
        }

        return described;
    }

    // It reads the members of the JSON type, as the query command and the prefab reader do. A member that follows from
    // others is left out, because a file cannot set it.
    private static JsonArray DescribeFields(JsonTypeInfo jsonType, JsonObject defaults)
    {
        JsonArray described = [];
        foreach (JsonPropertyInfo member in jsonType.Properties)
        {
            if (member is not { Get: not null, Set: not null })
                continue;

            string name = JsonNamingPolicy.CamelCase.ConvertName(member.Name);
            if (defaults[name] is not { } value)
                continue;

            Type held = member.PropertyType;
            JsonObject row = new()
            {
                ["name"] = name,
                ["type"] = held.Name,
                ["default"] = value.DeepClone(),
            };
            // The values of a field that is one of a set, as the JSON writes them.
            if (held.IsEnum)
            {
                row["values"] = new JsonArray([
                    .. Enum.GetNames(held).Select(name => (JsonNode?)JsonNamingPolicy.SnakeCaseLower.ConvertName(name)),
                ]);
            }

            described.Add(row);
        }

        return described;
    }
}
