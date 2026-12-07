using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Magic.Utils;

namespace Magic.Files;

/// <summary>
/// The one JSON dialect for each file that the engine reads, which fails loudly on a misspelt or broken file.
/// </summary>
/// <remarks>
/// Keys are camelCase and match exactly. Enums are their names in snake_case (<c>"clamp"</c>, <c>"masked"</c>).
/// Comments and trailing commas are allowed. Public fields are read as properties are. A property with no setter is
/// left out when it is written. A float that is infinite or not a number is written and read as <c>"Infinity"</c>,
/// <c>"-Infinity"</c> or <c>"NaN"</c>. It refuses a key that the type does not have, a null where the type allows none,
/// and a missing required constructor parameter. Safe from any thread.
/// </remarks>
public static class Json
{
    /// <summary>
    /// The dialect, for .NET's serializer itself: <c>JsonSerializer.Deserialize&lt;T&gt;(json, Json.Options)</c>. It
    /// cannot be changed.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = CreateDialect();

    // For a file that a person reads and edits.
    internal static JsonSerializerOptions Indented { get; } = CreateIndented();

    // Made from Options, so it must stay after Options.
    private static JsonSerializerOptions WithoutDefaults { get; } = CreateWithoutDefaults();

    /// <summary>
    /// Reads <paramref name="utf8"/> in the dialect. It skips a byte order mark, which some editors on Windows write.
    /// </summary>
    public static Result<T> Read<T>(ReadOnlySpan<byte> utf8)
    {
        ReadOnlySpan<byte> byteOrderMark = Encoding.UTF8.Preamble;
        if (utf8.StartsWith(byteOrderMark))
            utf8 = utf8[byteOrderMark.Length..];

        try
        {
            return ToResult(JsonSerializer.Deserialize<T>(utf8, Options));
        }
        catch (Exception ex) when (ex is NotSupportedException or JsonException)
        {
            return Result.Failure(ex.Message);
        }
    }

    public static Result<object> Read(JsonElement json, Type type)
    {
        try
        {
            return ToResult(json.Deserialize(type, Options));
        }
        catch (Exception ex) when (ex is NotSupportedException or JsonException)
        {
            return Result.Failure(ex.Message);
        }
    }

    /// <summary>
    /// Writes <paramref name="value"/> in the dialect. It fails for a type that the serializer does not take, or one
    /// that refers to itself.
    /// </summary>
    public static Result<JsonElement> Write(object? value, Type type) => Write(value, type, Options);

    /// <summary>
    /// <see cref="Write(object?, Type)"/> as a node, which a <see cref="JsonObject"/> can hold.
    /// </summary>
    public static Result<JsonNode?> WriteNode(object? value, Type type)
    {
        Result<JsonElement> json = Write(value, type);

        return json.Ok ? Result.Success(JsonNode.Parse(json.Value.GetRawText())) : Result.Failure(json.Error);
    }

    /// <summary>
    /// Writes <paramref name="value"/> in the dialect, with or without the defaults of its type.
    /// </summary>
    /// <remarks>
    /// Without <paramref name="includesDefaults"/>, it is what a person writes in a file: at each depth, a member that
    /// holds what a new instance of its own type holds is left out, so <see cref="Read(JsonElement, Type)"/> makes the
    /// same value from it. A type that cannot be made without values keeps every member, and a required member is always
    /// written.
    /// </remarks>
    public static Result<JsonElement> Write(object value, Type type, bool includesDefaults) =>
        Write(value, type, includesDefaults ? Options : WithoutDefaults);

    private static Result<JsonElement> Write(object? value, Type type, JsonSerializerOptions options)
    {
        try
        {
            return Result.Success(JsonSerializer.SerializeToElement(value, type, options));
        }
        catch (Exception ex)
            when (ex is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
        {
            return Result.Failure(ex.Message);
        }
    }

    private static JsonSerializerOptions CreateDialect()
    {
        JsonSerializerOptions options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            IncludeFields = true,
            IgnoreReadOnlyProperties = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        };
        options.MakeReadOnly(populateMissingResolver: true);

        return options;
    }

    private static JsonSerializerOptions CreateIndented()
    {
        JsonSerializerOptions options = new(Options) { WriteIndented = true };
        options.MakeReadOnly();

        return options;
    }

    private static JsonSerializerOptions CreateWithoutDefaults()
    {
        JsonSerializerOptions options = new(Options)
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { LeaveOutDefaults } },
        };
        options.MakeReadOnly();

        return options;
    }

    // Makes a new instance at each write and keeps none, so the load context of a gem unloads with its types.
    private static void LeaveOutDefaults(JsonTypeInfo described)
    {
        if (described.Kind != JsonTypeInfoKind.Object)
            return;

        foreach (JsonPropertyInfo member in described.Properties)
        {
            // A member that nothing can set is not read back, so it stays as the dialect has it. A required member
            // stays too, because the reader refuses a file without it.
            if (member.Get is not { } read || member.Set is null || member.IsRequired)
                continue;

            member.ShouldSerialize = (_, held) =>
                !(
                    described.Type.CreateDefault() is { Ok: true } fresh
                    && IsSame(held, read(fresh.Value), member.PropertyType)
                );
        }
    }

    // Also compares the JSON, for a type that does not compare its own values, such as a list.
    private static bool IsSame(object? held, object? other, Type type) =>
        Equals(held, other)
        || JsonNode.DeepEquals(
            JsonSerializer.SerializeToNode(held, type, Options),
            JsonSerializer.SerializeToNode(other, type, Options)
        );

    // JSON's null is no value.
    private static Result<T> ToResult<T>(T? value) =>
        value is null ? Result.Failure("it is null.") : Result.Success(value);
}
