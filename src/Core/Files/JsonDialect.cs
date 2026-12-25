using System.Collections.Immutable;
using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Magic.Utils;

namespace Magic.Files;

/// <summary>
/// The dialect of <see cref="Json"/> over one list of contexts, as a run gives it to the parts that read and write
/// components.
/// </summary>
/// <remarks>
/// A component such as <see cref="Ecs.Components.Renderer"/> holds only the number of what the run holds for it. The
/// dialect of the run, which the services give, knows where that is, so it alone reads and writes a component. Safe
/// from any thread.
/// </remarks>
public sealed class JsonDialect
{
    // The dialect without the defaults of each type.
    private readonly JsonSerializerOptions _withoutDefaults;

    // The dialect with each member by its name in C#.
    private readonly JsonSerializerOptions _members;

    internal JsonDialect(ImmutableArray<JsonSerializerContext> contexts)
        : this(
            new JsonSerializerOptions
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
                TypeInfoResolver = JsonTypeInfoResolver.Combine([.. contexts]).WithAddedModifier(OrderAsDeclared),
            }
        ) { }

    private JsonDialect(JsonSerializerOptions options)
    {
        Options = options;
        Options.MakeReadOnly();

        Indented = new JsonSerializerOptions(Options) { WriteIndented = true };
        Indented.MakeReadOnly();

        _withoutDefaults = new JsonSerializerOptions(Options)
        {
            TypeInfoResolver = Options.TypeInfoResolver?.WithAddedModifier(LeaveOutDefaults),
        };
        _withoutDefaults.MakeReadOnly();

        _members = new JsonSerializerOptions(Options) { PropertyNamingPolicy = null };
        _members.MakeReadOnly();
    }

    /// <summary>
    /// The dialect, for .NET's serializer itself.
    /// </summary>
    public JsonSerializerOptions Options { get; }

    /// <summary>
    /// <see cref="Options"/> with indents, for a file or a text that a person reads and edits.
    /// </summary>
    internal JsonSerializerOptions Indented { get; }

    /// <inheritdoc cref="Json.Read{T}(ReadOnlySpan{byte})"/>
    public Result<T> Read<T>(ReadOnlySpan<byte> utf8)
    {
        ReadOnlySpan<byte> byteOrderMark = Encoding.UTF8.Preamble;
        if (utf8.StartsWith(byteOrderMark))
            utf8 = utf8[byteOrderMark.Length..];

        try
        {
            return ToResult(JsonSerializer.Deserialize(utf8, Options.GetTypeInfo<T>()));
        }
        catch (Exception ex) when (ex is NotSupportedException or JsonException)
        {
            return Result.Failure(ex.Message);
        }
    }

    public Result<object> Read(JsonElement json, Type type)
    {
        try
        {
            return ToResult(json.Deserialize(Options.GetTypeInfo(type)));
        }
        catch (Exception ex) when (ex is NotSupportedException or JsonException)
        {
            return Result.Failure(ex.Message);
        }
    }

    /// <inheritdoc cref="Json.Write(object?, Type)"/>
    public Result<JsonElement> Write(object? value, Type type) => Write(value, type, Options);

    /// <inheritdoc cref="Json.Write(object, Type, bool)"/>
    public Result<JsonElement> Write(object value, Type type, bool includesDefaults) =>
        Write(value, type, includesDefaults ? Options : _withoutDefaults);

    /// <inheritdoc cref="Json.WriteNode(object?, Type)"/>
    public Result<JsonNode?> WriteNode(object? value, Type type)
    {
        Result<JsonElement> json = Write(value, type);

        return json.Ok ? Result.Success(JsonNode.Parse(json.Value.GetRawText())) : Result.Failure(json.Error);
    }

    /// <summary>
    /// The dialect with <paramref name="converters"/> too, each of which goes before the converter that its type names.
    /// </summary>
    internal JsonDialect With(params ReadOnlySpan<JsonConverter> converters)
    {
        JsonSerializerOptions options = new(Options);
        foreach (JsonConverter converter in converters)
        {
            options.Converters.Add(converter);
        }

        return new JsonDialect(options);
    }

    /// <inheritdoc cref="Json.FindContract(Type)"/>
    internal Result<JsonTypeInfo> FindContract(Type type)
    {
        try
        {
            return Result.Success(_members.GetTypeInfo(type));
        }
        catch (NotSupportedException ex)
        {
            return Result.Failure(ex.Message);
        }
    }

    // The generator lists the properties of a type from a compiled library by name, not in the order that the type
    // declares them, so a size has its height first. The CLI reads and writes the parts of a value in contract
    // order, as "2560 1440" for a width and a height.
    private static void OrderAsDeclared(JsonTypeInfo contract)
    {
        if (contract.Type != typeof(Size) && contract.Type != typeof(SizeF))
            return;

        foreach (JsonPropertyInfo member in contract.Properties)
        {
            if (string.Equals(member.Name, nameof(Size.Width), StringComparison.OrdinalIgnoreCase))
                member.Order = -1;
        }
    }

    private static Result<JsonElement> Write(object? value, Type type, JsonSerializerOptions options)
    {
        try
        {
            return Result.Success(JsonSerializer.SerializeToElement(value, options.GetTypeInfo(type)));
        }
        catch (Exception ex)
            when (ex is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
        {
            return Result.Failure(ex.Message);
        }
    }

    // JSON's null is no value.
    private static Result<T> ToResult<T>(T? value) =>
        value is null ? Result.Failure("it is null.") : Result.Success(value);

    // Makes a new instance at each write and keeps none, so the load context of a gem unloads with its types.
    private void LeaveOutDefaults(JsonTypeInfo described)
    {
        if (described.Kind != JsonTypeInfoKind.Object || described.CreateObject is not { } create)
            return;

        foreach (JsonPropertyInfo member in described.Properties)
        {
            // A member that nothing can set is not read back, so it stays as the dialect has it. A required member
            // stays too, because the reader refuses a file without it.
            if (member.Get is not { } read || member.Set is null || member.IsRequired)
                continue;

            member.ShouldSerialize = (_, held) => !IsSame(held, read(create()), member.PropertyType);
        }
    }

    // Also compares the JSON, for a type that does not compare its own values, such as a list.
    private bool IsSame(object? held, object? other, Type type)
    {
        if (Equals(held, other))
            return true;

        JsonTypeInfo contract = Options.GetTypeInfo(type);

        return JsonNode.DeepEquals(
            JsonSerializer.SerializeToNode(held, contract),
            JsonSerializer.SerializeToNode(other, contract)
        );
    }
}
