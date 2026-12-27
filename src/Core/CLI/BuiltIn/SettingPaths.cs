using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Setting;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// Reads and writes a setting, or a member of its value, named by a CLI path such as <c>Window.Title</c> or
/// <c>Rendering.Sky.Sun.DirectionToLight</c>.
/// </summary>
/// <remarks>
/// The first words of a path are the key of the setting: its category, which can hold a dot, and its name. The words
/// after them are members of its value, to any depth, each named as <see cref="EntityPaths"/> names a member.
/// </remarks>
internal static class SettingPaths
{
    /// <summary>
    /// The setting that <paramref name="path"/> starts with, and the members after its key; null when no gem that runs
    /// has the key.
    /// </summary>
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

    /// <summary>
    /// Whether <paramref name="category"/> is <paramref name="named"/> or a category under it, as
    /// <c>Rendering.Shadows</c> is under <c>Rendering</c>.
    /// </summary>
    public static bool IsIn(string category, string named) =>
        category.StartsWith(named, StringComparison.OrdinalIgnoreCase)
        && (category.Length == named.Length || category[named.Length] == '.');

    /// <summary>
    /// The value of <paramref name="property"/>, or of the member that <paramref name="members"/> name, as JSON, or why
    /// there is none.
    /// </summary>
    public static Result<JsonNode?> Read(JsonDialect json, SettingProperty property, string[] members)
    {
        object? value = property.Value;
        if (members.Length == 0)
            return json.WriteNode(value, property.Type);

        if (value is null)
            return Result.Failure($"{property.Key} is null.");

        Result<(object Value, Type Type)> member = EntityPaths.ReadMembers(json, value, value.GetType(), members);

        return member.Ok ? json.WriteNode(member.Value.Value, member.Value.Type) : Result.Failure(member.Error);
    }

    /// <summary>
    /// Writes <paramref name="values"/> into <paramref name="property"/>, or into the member that
    /// <paramref name="members"/> name, or returns why not.
    /// </summary>
    public static Result Write(
        JsonDialect json,
        SettingProperty property,
        string[] members,
        ReadOnlySpan<string> values
    )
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
