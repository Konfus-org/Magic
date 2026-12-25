using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Magic.Files;

namespace Magic.Utils;

/// <summary>
/// A value as the CLI types it: JSON, or bare words for text, a choice, the parts of a value or a list.
/// </summary>
/// <remarks>
/// Text or a choice is one bare word. A value with several parts is one word per part, in their order (<c>1 2 3</c>
/// for a position, <c>2560 1440</c> for a size). A list is one word per element (<c>Bloom Exposure</c>).
/// </remarks>
public static class ValueText
{
    /// <summary>
    /// Reads <paramref name="words"/> as one <paramref name="type"/>, or as one word for each part of a value that has
    /// several parts; or tells why they are not one.
    /// </summary>
    /// <remarks>
    /// <paramref name="json"/> is the dialect of the run, which the services give. A value of a component needs it.
    /// </remarks>
    public static Result<object> Parse(JsonDialect json, Type type, ReadOnlySpan<string> words)
    {
        if (words.IsEmpty)
            return Result.Failure($"it needs a {type.Name}.");

        Result<JsonTypeInfo> contract = json.FindContract(type);
        if (!contract.Ok)
            return Result.Failure(contract.Error);

        // A list typed whole as JSON reads as one value; else each word is an element.
        if (contract.Value.Kind == JsonTypeInfoKind.Enumerable && !(words.Length == 1 && IsJson(words[0])))
            return ParseOne(json, type, $"[{string.Join(',', words.ToArray().Select(ToJson))}]");

        if (words.Length == 1)
            return ParseOne(json, type, words[0]);

        JsonPropertyInfo[] parts = GetParts(contract.Value);
        if (parts.Length != words.Length)
        {
            return Result.Failure(
                $"a {type.Name} takes one value in JSON, or {parts.Length} for {string.Join(", ", parts.Select(part => part.Name))}, not {words.Length}."
            );
        }

        if (contract.Value.CreateObject?.Invoke() is not { } made)
            return Result.Failure($"a {type.Name} cannot be made from its parts.");

        for (int i = 0; i < parts.Length; i++)
        {
            Result<object> value = ParseOne(json, parts[i].PropertyType, words[i]);
            if (!value.Ok)
                return Result.Failure($"{parts[i].Name}: {value.Error}");

            parts[i].Set?.Invoke(made, value.Value);
        }

        return Result.Success(made);
    }

    /// <summary>
    /// The words of <paramref name="text"/>: a JSON object, array or string stays one word, and other text splits at
    /// its spaces.
    /// </summary>
    public static string[] Split(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length > 0 && "{[\"".Contains(trimmed[0], StringComparison.Ordinal))
            return [trimmed];

        return trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// Writes <paramref name="value"/> as <see cref="Parse"/> reads it: one word for each part of a value that has
    /// several parts, else JSON.
    /// </summary>
    public static string Format(JsonDialect json, object value)
    {
        JsonPropertyInfo[] parts = json.FindContract(value.GetType()) is { Ok: true } contract
            ? GetParts(contract.Value)
            : [];
        if (parts.Length < 2)
            return FormatOne(json, value);

        return string.Join(' ', parts.Select(part => FormatOne(json, part.Get?.Invoke(value))));
    }

    // A bare word reads as a JSON string, for text or a choice.
    private static Result<object> ParseOne(JsonDialect json, Type type, string text)
    {
        Result<JsonElement> element = json.Read<JsonElement>(Encoding.UTF8.GetBytes(ToJson(text)));
        if (!element.Ok)
            return Result.Failure($"'{text}' is not JSON: {element.Error}");

        Result<object> read = json.Read(element.Value, type);
        if (!read.Ok)
            return Result.Failure($"'{text}' is not a {type.Name}: {read.Error}");

        // A choice also reads from a number, which may name none of its values.
        if (type.IsEnum && !Enum.IsDefined(type, read.Value))
            return Result.Failure($"{text} is none of {string.Join(", ", Enum.GetNames(type))}.");

        return read;
    }

    private static string FormatOne(JsonDialect json, object? value)
    {
        Result<JsonElement> written = json.Write(value, value?.GetType() ?? typeof(object));
        if (!written.Ok)
            return value?.ToString() ?? "null";

        // Text or a choice is written bare when it reads back as the same text.
        if (
            written.Value.ValueKind == JsonValueKind.String
            && written.Value.GetString() is { Length: > 0 } text
            && !IsJson(text)
            && !text.Contains(' ', StringComparison.Ordinal)
        )
        {
            return text;
        }

        return written.Value.GetRawText();
    }

    private static string ToJson(string text) => IsJson(text) ? text : JsonSerializer.Serialize(text);

    // A bare word, such as the name of a choice, is not JSON.
    private static bool IsJson(string text) =>
        text is "true" or "false" or "null"
        || (text.Length > 0 && "-+.0123456789{[\"".Contains(text[0], StringComparison.Ordinal));

    // The parts of a value, in the order that the CLI types them: the members of its contract that can be read
    // and written, by their order in the contract.
    private static JsonPropertyInfo[] GetParts(JsonTypeInfo contract) =>
        contract.Kind == JsonTypeInfoKind.Object
            ?
            [
                .. contract
                    .Properties.Where(static member => member is { Get: not null, Set: not null })
                    .OrderBy(static member => member.Order),
            ]
            : [];
}
