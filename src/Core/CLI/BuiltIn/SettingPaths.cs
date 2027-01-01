using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Setting;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

// Reads and writes a setting, or a member of its value, named by a CLI path such as Window.Title or
// Rendering.Sky.Sun.DirectionToLight.
// The first words of a path are the key of the setting: its category, which can hold a dot, and its name. The words
// after them are members of its value, to any depth, each named as EntityPaths names a member.
internal static class SettingPaths
{
    // The setting that path starts with, and the members after its key; null when no gem that runs
    // has the key.
    public static (SettingProperty Property, string[] Members)? Find(Settings settings, string path)
    {
        string[] words = path.Split('.');

        // A category can hold a dot, so the key is the longest start of the path that is one.
        for (int count = words.Length; count >= 2; count--)
        {
            if (settings.Find(string.Join('.', words[..count])) is { Ok: true } found)
                return (found.Value, words[count..]);
        }

        return null;
    }

    // Whether category is named or a category under it, as
    // Rendering.Shadows is under Rendering.
    public static bool IsIn(string category, string named) =>
        category.StartsWith(named, StringComparison.OrdinalIgnoreCase)
        && (category.Length == named.Length || category[named.Length] == '.');

    // The value of property, or of the member that members name, as JSON, or why
    // there is none.
    public static Result<JsonNode?> Read(JsonFormat json, SettingProperty property, string[] members)
    {
        object? value = property.Value;
        if (members.Length == 0)
            return json.WriteNode(value, property.Type);

        if (value is null)
            return Result.Failure($"{property.Key} is null.");

        return EntityPaths.ReadNode(json, value, value.GetType(), members);
    }

    // Writes values into property, or into the member that
    // members name, or returns why not.
    public static Result Write(JsonFormat json, SettingProperty property, string[] members, ReadOnlySpan<string> values)
    {
        if (members.Length == 0)
            return property.Set(values);

        if (property.Value is not { } value)
            return Result.Failure($"{property.Key} is null.");

        // A struct is a copy, which goes back through the setter.
        if (property.IsReadOnly && value.GetType().IsValueType)
            return Result.Failure($"{property.Key} is read-only.");

        Result written = EntityPaths.WriteMembers(json, value, value.GetType(), members, values);
        if (written.Ok && !property.IsReadOnly)
            property.Value = value;

        return written;
    }
}
