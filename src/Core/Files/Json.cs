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
/// The one JSON dialect for each file that the engine reads, which fails loudly on a misspelt or broken file.
/// </summary>
/// <remarks>
/// <para>
/// Keys are camelCase and match exactly. Enums are their names in snake_case (<c>"clamp"</c>, <c>"masked"</c>).
/// Comments and trailing commas are allowed. Public fields are read as properties are. A property with no setter is
/// left out when it is written. A float that is infinite or not a number is written and read as <c>"Infinity"</c>,
/// <c>"-Infinity"</c> or <c>"NaN"</c>. It refuses a key that the type does not have, a null where the type allows none,
/// and a missing required constructor parameter. Safe from any thread.
/// </para>
/// <para>
/// It reads and writes only the types of the JSON contexts that .NET generates: Core's, and the one of each gem that
/// runs (<see cref="Projects.GemDescription.Json"/>). A type of no context fails, as no type is read by reflection.
/// </para>
/// </remarks>
public static class Json
{
    private static readonly Lock _gate = new();

    // Core's first, then each gem's in the order that the gems registered.
    private static ImmutableArray<JsonSerializerContext> _contexts = [.. Registration.Core.Given.Contexts];

    // Made again each time a context comes or goes, as the options keep the contract of each type that they read. So
    // no options outlive the load context of a gem.
    private static volatile Dialect _dialect = new(_contexts);

    /// <summary>
    /// The dialect, for .NET's serializer itself:
    /// <c>JsonSerializer.Deserialize(json, Json.Options.GetTypeInfo(type))</c>.
    /// </summary>
    /// <remarks>
    /// It cannot be changed, and it is a new instance when a gem starts or ends, so get it for each use.
    /// </remarks>
    public static JsonSerializerOptions Options => _dialect.Options;

    /// <summary>
    /// <see cref="Options"/> with indents, for a file or a text that a person reads and edits.
    /// </summary>
    public static JsonSerializerOptions Indented => _dialect.Indented;

    private static JsonSerializerOptions WithoutDefaults => _dialect.WithoutDefaults;

    /// <summary>
    /// Reads <paramref name="utf8"/> in the dialect.
    /// </summary>
    /// <remarks>
    /// It skips a byte order mark, which some editors on Windows write.
    /// </remarks>
    public static Result<T> Read<T>(ReadOnlySpan<byte> utf8)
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

    public static Result<object> Read(JsonElement json, Type type)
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

    /// <summary>
    /// Writes <paramref name="value"/> in the dialect.
    /// </summary>
    /// <remarks>
    /// It fails for a type that the serializer does not take, or one that refers to itself.
    /// </remarks>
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
    /// same value from it. A type that cannot be made without values keeps every member, and a required member is
    /// always written.
    /// </remarks>
    public static Result<JsonElement> Write(object value, Type type, bool includesDefaults) =>
        Write(value, type, includesDefaults ? Options : WithoutDefaults);

    /// <summary>
    /// The contract of <paramref name="type"/> with each member by its name in C#, for code that reads and writes the
    /// members of a value by name, such as the settings store, the CLI and a script's save.
    /// </summary>
    /// <remarks>
    /// It fails for a type of no context.
    /// </remarks>
    public static Result<JsonTypeInfo> FindContract(Type type)
    {
        try
        {
            return Result.Success(_dialect.Members.GetTypeInfo(type));
        }
        catch (NotSupportedException ex)
        {
            return Result.Failure(ex.Message);
        }
    }

    /// <summary>
    /// Reads and writes the types of <paramref name="contexts"/> until the subscription ends.
    /// </summary>
    /// <remarks>
    /// Each call builds the dialect again, so register the contexts of a run in one call.
    /// </remarks>
    internal static Subscription Register(ImmutableArray<JsonSerializerContext> contexts)
    {
        lock (_gate)
        {
            _contexts = _contexts.AddRange(contexts);
            _dialect = new Dialect(_contexts);
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                _contexts = _contexts.RemoveRange(contexts);
                _dialect = new Dialect(_contexts);
            }
        });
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

    // Makes a new instance at each write and keeps none, so the load context of a gem unloads with its types.
    private static void LeaveOutDefaults(JsonTypeInfo described)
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
    private static bool IsSame(object? held, object? other, Type type)
    {
        if (Equals(held, other))
            return true;

        JsonTypeInfo contract = Options.GetTypeInfo(type);

        return JsonNode.DeepEquals(
            JsonSerializer.SerializeToNode(held, contract),
            JsonSerializer.SerializeToNode(other, contract)
        );
    }

    // JSON's null is no value.
    private static Result<T> ToResult<T>(T? value) =>
        value is null ? Result.Failure("it is null.") : Result.Success(value);

    // The options of the dialect over one list of contexts.
    private sealed class Dialect
    {
        public Dialect(ImmutableArray<JsonSerializerContext> contexts)
        {
            Options = new JsonSerializerOptions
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
            };
            Options.MakeReadOnly();

            Indented = new JsonSerializerOptions(Options) { WriteIndented = true };
            Indented.MakeReadOnly();

            WithoutDefaults = new JsonSerializerOptions(Options)
            {
                TypeInfoResolver = Options.TypeInfoResolver.WithAddedModifier(LeaveOutDefaults),
            };
            WithoutDefaults.MakeReadOnly();

            Members = new JsonSerializerOptions(Options) { PropertyNamingPolicy = null };
            Members.MakeReadOnly();
        }

        public JsonSerializerOptions Options { get; }

        public JsonSerializerOptions Indented { get; }

        public JsonSerializerOptions WithoutDefaults { get; }

        public JsonSerializerOptions Members { get; }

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
    }
}
