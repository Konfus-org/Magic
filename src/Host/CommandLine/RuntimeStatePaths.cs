using System.Text.Json;
using System.Text.Json.Nodes;
using Magic.Configuration;
using Magic.Files;
using Magic.Utils;

namespace Magic.CommandLine;

/// <summary>
/// Reads and writes a property of the runtime state of a part, named by a console path such as <c>Window.Title</c>.
/// </summary>
/// <remarks>
/// A path is the state's category, then a property by the name that the console gives it, then the property's members
/// to any depth, each named as <see cref="EntityPaths"/> names a member. The category alone is each of the properties.
/// </remarks>
internal static class RuntimeStatePaths
{
    /// <summary>
    /// The value at <paramref name="path"/> under <paramref name="state"/> as JSON, or why there is none.
    /// </summary>
    public static Result<JsonNode?> Read(RuntimeState state, string path)
    {
        string[] members = path.Split('.')[1..];
        if (members.Length == 0)
        {
            JsonObject all = [];
            foreach (RuntimeProperty each in state.Properties)
            {
                Result<JsonNode?> read = ToJson(each.Info.GetValue(state.Value), each.Info.PropertyType);
                if (!read.Ok)
                    return read;

                all[Json.Options.PropertyNamingPolicy?.ConvertName(each.Name) ?? each.Name] = read.Value;
            }

            return Result.Success<JsonNode?>(all);
        }

        if (state.Find(members[0]) is not { } property)
            return Result.Failure($"{state.Category} has no {members[0]}.");

        object? value = property.Info.GetValue(state.Value);
        if (members.Length == 1)
            return ToJson(value, property.Info.PropertyType);

        if (value is null)
            return Result.Failure($"{state.Category}.{property.Name} is null.");

        Result<(object Value, Type Type)> member = EntityPaths.ReadMembers(value, value.GetType(), members.AsSpan(1));

        return member.Ok ? ToJson(member.Value.Value, member.Value.Type) : Result.Failure(member.Error);
    }

    /// <summary>
    /// Writes <paramref name="values"/> at <paramref name="path"/> under <paramref name="state"/>, or returns why not.
    /// </summary>
    public static Result Write(RuntimeState state, string path, ReadOnlySpan<string> values)
    {
        string[] members = path.Split('.')[1..];
        if (members.Length == 0)
            return Result.Failure($"{path} is not one value; name one of its properties.");

        if (state.Find(members[0]) is not { } property)
            return Result.Failure($"{state.Category} has no {members[0]}.");

        if (members.Length == 1 && !property.IsSettable)
            return Result.Failure($"{path} is read-only.");

        // The property goes by its own name from here, as the members under it do.
        members[0] = property.Info.Name;

        return EntityPaths.WriteMembers(state.Value, state.Type, members, values);
    }

    private static Result<JsonNode?> ToJson(object? value, Type type)
    {
        Result<JsonElement> json = Json.Write(value, type);

        return json.Ok ? Result.Success(JsonNode.Parse(json.Value.GetRawText())) : Result.Failure(json.Error);
    }
}
