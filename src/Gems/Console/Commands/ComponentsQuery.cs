using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Files;
using Magic.Media;
using Magic.Utils;

namespace Magic.CommandLine.Commands;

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
    public static JsonObject Describe() =>
        new()
        {
            ["components"] = DescribeTypes(ComponentDefinitions.All.Select(component => component.Type)),
            ["assets"] = DescribeTypes([typeof(Material), typeof(MaterialParam)]),
        };

    /// <summary>
    /// <c>query components</c>, which prints what <see cref="Describe"/> gives.
    /// </summary>
    internal static ConsoleQuery Create() =>
        new(
            "components",
            "Prints each component type that the run knows, and the material types, with each field's name, type and default value",
            _ => Describe()
        );

    /// <summary>
    /// Each type of <paramref name="types"/>: its name, and each field that a file can set.
    /// </summary>
    private static JsonArray DescribeTypes(IEnumerable<Type> types)
    {
        JsonArray described = [];
        foreach (Type type in types)
        {
            // What each field holds before anything sets one: a new instance, written with every value.
            Result<JsonTypeInfo> contract = Json.FindContract(type);
            Result<JsonNode?> written = contract switch
            {
                { Ok: false } => Result.Failure(contract.Error),
                { Value.CreateObject: { } create } => Json.WriteNode(create(), type),
                _ => Result.Failure($"a {type.Name} cannot be made without values."),
            };
            if (!written.Ok)
            {
                Log.Info($"{type.Name} is left out: {written.Error}");

                continue;
            }

            JsonNode? defaults = written.Value;
            JsonObject held = new() { ["type"] = type.Name, ["default"] = defaults?.DeepClone() };
            if (defaults is JsonObject fields && contract is { Ok: true, Value: { } members })
                held["fields"] = DescribeFields(members, fields);

            described.Add(held);
        }

        return described;
    }

    /// <summary>
    /// Each field of <paramref name="contract"/> that a file sets: the name that the JSON uses, the type, the default
    /// from <paramref name="defaults"/>, and the values of a field that is one of a set.
    /// </summary>
    /// <remarks>
    /// It reads the fields as the query command and the prefab reader do: the members of the contract. A member that
    /// follows from others is left out, because a file cannot set it.
    /// </remarks>
    private static JsonArray DescribeFields(JsonTypeInfo contract, JsonObject defaults)
    {
        JsonArray described = [];
        foreach (JsonPropertyInfo member in contract.Properties)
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
