using System.Collections.Immutable;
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
/// <para>
/// It does not read or write what only a run holds, such as the materials of a renderer: for a component, use the
/// <see cref="JsonDialect"/> that the services of the run give.
/// </para>
/// </remarks>
public static class Json
{
    private static readonly Lock _gate = new();

    // Core's first, then each gem's in the order that the gems registered.
    private static ImmutableArray<JsonSerializerContext> _contexts = [.. Registration.Core.Given.Contexts];

    // Made again each time a context comes or goes, as the options keep the contract of each type that they read. So
    // no options outlive the load context of a gem.
    private static volatile JsonDialect _dialect = new(_contexts);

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

    /// <summary>
    /// The dialect over the contexts of now, from which a run makes its own.
    /// </summary>
    internal static JsonDialect Dialect => _dialect;

    /// <summary>
    /// Reads <paramref name="utf8"/> in the dialect.
    /// </summary>
    /// <remarks>
    /// It skips a byte order mark, which some editors on Windows write.
    /// </remarks>
    public static Result<T> Read<T>(ReadOnlySpan<byte> utf8) => _dialect.Read<T>(utf8);

    public static Result<object> Read(JsonElement json, Type type) => _dialect.Read(json, type);

    /// <summary>
    /// Writes <paramref name="value"/> in the dialect.
    /// </summary>
    /// <remarks>
    /// It fails for a type that the serializer does not take, or one that refers to itself.
    /// </remarks>
    public static Result<JsonElement> Write(object? value, Type type) => _dialect.Write(value, type);

    /// <summary>
    /// <see cref="Write(object?, Type)"/> as a node, which a <see cref="JsonObject"/> can hold.
    /// </summary>
    public static Result<JsonNode?> WriteNode(object? value, Type type) => _dialect.WriteNode(value, type);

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
        _dialect.Write(value, type, includesDefaults);

    /// <summary>
    /// The contract of <paramref name="type"/> with each member by its name in C#, for code that reads and writes the
    /// members of a value by name, such as the settings store, the CLI and a script's save.
    /// </summary>
    /// <remarks>
    /// It fails for a type of no context.
    /// </remarks>
    public static Result<JsonTypeInfo> FindContract(Type type) => _dialect.FindContract(type);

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
            _dialect = new JsonDialect(_contexts);
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                _contexts = _contexts.RemoveRange(contexts);
                _dialect = new JsonDialect(_contexts);
            }
        });
    }
}
