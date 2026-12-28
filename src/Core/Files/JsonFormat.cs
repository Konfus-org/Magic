using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.Files;

/// <summary>
/// The one JSON format for each file that the engine reads, which fails loudly on a misspelled or broken file.
/// </summary>
/// <remarks>
/// <para>
/// Keys are camelCase and match exactly. Enums are their names in snake_case (<c>"clamp"</c>, <c>"masked"</c>).
/// Comments and trailing commas are allowed. Public fields are read as properties are. A property with no setter is
/// left out when it is written. A float that is infinite or not a number is written and read as <c>"Infinity"</c>,
/// <c>"-Infinity"</c> or <c>"NaN"</c>. It refuses a key that the type does not have, a null where the type allows none,
/// and a missing required constructor parameter.
/// </para>
/// <para>
/// It reads and writes only the types of the JSON contexts that it is made from, which .NET generates. A type of no
/// context fails, as no type is read by reflection. It never changes after it is made, so any thread can use it.
/// </para>
/// <para>
/// A run makes its own, from Core's context and the one of each gem that runs
/// (<see cref="Gem.GemDescription.Json"/>), and the services give it. Take that one. A component such as
/// <see cref="Ecs.Components.Renderer"/> holds only the number of what the run holds for it, so only the format of
/// that run reads and writes it.
/// </para>
/// </remarks>
public sealed class JsonFormat
{
    // The format without the defaults of each type.
    private readonly JsonSerializerOptions _withoutDefaults;

    // The format with each member by its name in C#.
    private readonly JsonSerializerOptions _members;

    /// <summary>
    /// Makes the format of the types of <paramref name="contexts"/>.
    /// </summary>
    /// <remarks>
    /// Each asset handle that it reads goes into <paramref name="handles"/>. Each of <paramref name="converters"/> goes
    /// before the converter that its type names.
    /// </remarks>
    internal JsonFormat(
        IEnumerable<JsonSerializerContext> contexts,
        HandleRecords handles,
        params ReadOnlySpan<JsonConverter> converters
    )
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
            TypeInfoResolver = JsonTypeInfoResolver
                .Combine([.. contexts])
                .WithAddedModifier(OrderAsDeclared)
                .WithAddedModifier(RecordHandles),
        };
        foreach (JsonConverter converter in converters)
        {
            Options.Converters.Add(converter);
        }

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

        void RecordHandles(JsonTypeInfo jsonType)
        {
            if (jsonType.Type.IsAssignableTo(typeof(IAssetHandle)))
                jsonType.OnDeserialized = handle => handles.Add(((IAssetHandle)handle).Id);
        }
    }

    /// <summary>
    /// The format, for .NET's serializer itself:
    /// <c>JsonSerializer.Deserialize(text, json.Options.GetTypeInfo(type))</c>.
    /// </summary>
    /// <remarks>
    /// It cannot be changed.
    /// </remarks>
    public JsonSerializerOptions Options { get; }

    /// <summary>
    /// <see cref="Options"/> with indents, for a file or a text that a person reads and edits.
    /// </summary>
    public JsonSerializerOptions Indented { get; }

    /// <summary>
    /// The format of Core's own types, for code with no run, such as the read of the project file that says which
    /// gems run.
    /// </summary>
    /// <remarks>
    /// It refuses a component by its name, and one whose value a run holds. Code of a run takes the format that the
    /// services give.
    /// </remarks>
    internal static JsonFormat Core { get; } = new(Registration.Core.Given.Contexts, new HandleRecords());

    /// <summary>
    /// Reads <paramref name="utf8"/> in the format.
    /// </summary>
    /// <remarks>
    /// It skips a byte order mark, which some editors on Windows write.
    /// </remarks>
    public Result<T> Read<T>(ReadOnlySpan<byte> utf8)
    {
        ReadOnlySpan<byte> byteOrderMark = Encoding.UTF8.Preamble;
        if (utf8.StartsWith(byteOrderMark))
            utf8 = utf8[byteOrderMark.Length..];

        try
        {
            return ToResult(JsonSerializer.Deserialize(utf8, Options.GetTypeInfo<T>()));
        }
        // A collection throws an ArgumentException for an entry that it refuses, such as a param that is null.
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or JsonException)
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
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or JsonException)
        {
            return Result.Failure(ex.Message);
        }
    }

    /// <summary>
    /// Writes <paramref name="value"/> in the format.
    /// </summary>
    /// <remarks>
    /// It fails for a type that the serializer does not take, or one that refers to itself.
    /// </remarks>
    public Result<JsonElement> Write(object? value, Type type) => Write(value, type, Options);

    /// <summary>
    /// Writes <paramref name="value"/> in the format, with or without the defaults of its type.
    /// </summary>
    /// <remarks>
    /// Without <paramref name="includesDefaults"/>, it is what a person writes in a file: at each depth, a member that
    /// holds what a new instance of its own type holds is left out, so <see cref="Read(JsonElement, Type)"/> makes the
    /// same value from it. A type that cannot be made without values keeps every member, and a required member is
    /// always written.
    /// </remarks>
    public Result<JsonElement> Write(object value, Type type, bool includesDefaults) =>
        Write(value, type, includesDefaults ? Options : _withoutDefaults);

    /// <summary>
    /// <see cref="Write(object?, Type)"/> as a node, which a <see cref="JsonObject"/> can hold.
    /// </summary>
    public Result<JsonNode?> WriteNode(object? value, Type type)
    {
        Result<JsonElement> json = Write(value, type);

        return json.Ok ? Result.Success(JsonNode.Parse(json.Value.GetRawText())) : Result.Failure(json.Error);
    }

    /// <summary>
    /// The JSON type of <paramref name="type"/> with each member by its name in C#, for code that reads and writes the
    /// members of a value by name, such as the settings store, the CLI and a script's save.
    /// </summary>
    /// <remarks>
    /// It fails for a type of no context.
    /// </remarks>
    public Result<JsonTypeInfo> FindJsonType(Type type)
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
    // declares them, so a size has its height first. The CLI reads and writes the parts of a value in the order
    // of its JSON type, as "2560 1440" for a width and a height.
    private static void OrderAsDeclared(JsonTypeInfo jsonType)
    {
        if (jsonType.Type != typeof(Size) && jsonType.Type != typeof(SizeF))
            return;

        foreach (JsonPropertyInfo member in jsonType.Properties)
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
            // A member that nothing can set is not read back, so it stays as the format has it. A required member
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

        JsonTypeInfo jsonType = Options.GetTypeInfo(type);

        return JsonNode.DeepEquals(
            JsonSerializer.SerializeToNode(held, jsonType),
            JsonSerializer.SerializeToNode(other, jsonType)
        );
    }

    /// <summary>
    /// Refuses a type that only the format of a run can read and write, so that code with no run cannot lose a value.
    /// </summary>
    /// <remarks>
    /// It is a type whose value is only the number of what the run holds, or <see cref="Ecs.IComponent"/>, whose types
    /// the gems of the run declare. The type names this converter, and the format of a run has the converter that
    /// reads and writes it.
    /// </remarks>
    internal sealed class RunOnly<T> : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw CreateRefusal();

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            throw CreateRefusal();

        private static NotSupportedException CreateRefusal() =>
            new($"A {typeof(T).Name} is read and written only with the {nameof(JsonFormat)} that the run provides.");
    }
}
