using System.Text.Json.Nodes;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;

namespace Magic.CommandLine;

/// <summary>
/// Reads and writes a setting, or a member of its value, named by a console path such as <c>Window.Title</c> or
/// <c>ForwardRendering.Sun.Direction</c>.
/// </summary>
/// <remarks>
/// The first two words of a path are the key of the setting. The words after them are members of its value, to any
/// depth, each named as <see cref="EntityPaths"/> names a member.
/// </remarks>
internal static class SettingPaths
{
    /// <summary>
    /// The setting that <paramref name="path"/> starts with, and the members after its key; null when no gem that runs
    /// has the key.
    /// </summary>
    public static (SettingProperty Property, string[] Members)? Find(SettingsManager settings, string path)
    {
        string[] words = path.Split('.');
        if (words.Length < 2 || settings.Find($"{words[0]}.{words[1]}") is not { } property)
            return null;

        return (property, words[2..]);
    }

    /// <summary>
    /// The value of <paramref name="property"/>, or of the member that <paramref name="members"/> name, as JSON, or why
    /// there is none.
    /// </summary>
    public static Result<JsonNode?> Read(SettingProperty property, string[] members)
    {
        object? value = property.Value;
        if (members.Length == 0)
            return Json.WriteNode(value, property.Type);

        if (value is null)
            return Result.Failure($"{property.Key} is null.");

        Result<(object Value, Type Type)> member = EntityPaths.ReadMembers(value, value.GetType(), members);

        return member.Ok ? Json.WriteNode(member.Value.Value, member.Value.Type) : Result.Failure(member.Error);
    }

    /// <summary>
    /// Writes <paramref name="values"/> into <paramref name="property"/>, or into the member that
    /// <paramref name="members"/> name, or returns why not.
    /// </summary>
    public static Result Write(
        SettingsManager settings,
        SettingProperty property,
        string[] members,
        ReadOnlySpan<string> values
    )
    {
        if (members.Length == 0)
            return settings.Set(property.Key, values);

        if (property.Value is not { } value)
            return Result.Failure($"{property.Key} is null.");

        // A struct is a copy, which goes back through the setter.
        if (property.IsReadOnly && value.GetType().IsValueType)
            return Result.Failure($"{property.Key} is read-only.");

        Result written = EntityPaths.WriteMembers(value, value.GetType(), members, values);
        if (written.Ok && !property.IsReadOnly)
            property.Value = value;

        return written;
    }
}
