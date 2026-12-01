using System.Collections.Immutable;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Files;
using Magic.Utils;

namespace Magic.Configuration;

/// <summary>
/// The parts with an <see cref="IRuntimeState"/> that the run holds, by their category, and the values that each
/// left when its run ended.
/// </summary>
/// <remarks>
/// It lasts for the whole process, so a part that is made again in the next run of the same project gets back the
/// values that the last one left. Nothing of it goes to disk. Use it on the game thread.
/// </remarks>
internal sealed class RuntimeStates(App app) : IRuntimeStateReader
{
    /// <summary>
    /// Each part that the run holds, by its category.
    /// </summary>
    private ImmutableDictionary<string, RuntimeState> _registered = ImmutableDictionary.Create<string, RuntimeState>(
        StringComparer.OrdinalIgnoreCase
    );

    /// <summary>
    /// What each part left when it ended, by its project and category, as <c>MountainCabin/Window</c>: a JSON object
    /// of each property that the console can set.
    /// </summary>
    private ImmutableDictionary<string, JsonObject> _left = [];

    /// <summary>
    /// Each part that the run holds.
    /// </summary>
    public IEnumerable<RuntimeState> All => _registered.Values;

    public JsonObject ReadAll()
    {
        JsonObject all = [];
        foreach (RuntimeState state in _registered.Values.OrderBy(state => state.Category, StringComparer.Ordinal))
        {
            foreach (RuntimeProperty property in state.Properties)
            {
                Result<JsonElement> value = Json.Write(property.Info.GetValue(state.Value), property.Info.PropertyType);
                all[$"{state.Category}.{property.Name}"] = value.Ok ? JsonNode.Parse(value.Value.GetRawText()) : null;
            }
        }

        return all;
    }

    /// <summary>
    /// The part whose category is the first word of <paramref name="path"/>, as <c>Window</c> of <c>Window.Title</c>;
    /// null when no part has it.
    /// </summary>
    public RuntimeState? Find(string path) => _registered.GetValueOrDefault(path.Split('.')[0]);

    /// <summary>
    /// Gives the console <paramref name="state"/>'s properties, after it writes back the values that the last part of
    /// its category left in this project, until the subscription ends. Then it keeps the values that the part left.
    /// </summary>
    /// <remarks>
    /// It throws, with the name of the type, for a part with no category or with a category that another part has.
    /// </remarks>
    public Subscription Register(IRuntimeState state)
    {
        RuntimeState registered = Describe(state);
        if (_registered.TryGetValue(registered.Category, out RuntimeState? other))
        {
            throw new InvalidOperationException(
                $"{other.Type.Name} and {registered.Type.Name} both have the runtime state {registered.Category}."
            );
        }

        // The key is taken now, as the project may change before the part ends.
        string key = $"{app.Project?.Name}/{registered.Category}";
        if (_left.TryGetValue(key, out JsonObject? left))
            Restore(registered, left);

        _registered = _registered.Add(registered.Category, registered);

        return new Subscription(() =>
        {
            _left = _left.SetItem(key, Capture(registered));
            _registered = _registered.Remove(registered.Category);
        });
    }

    /// <summary>
    /// The type of <paramref name="state"/> that has the category, its class or an interface of it, with the
    /// properties that the console shows.
    /// </summary>
    private static RuntimeState Describe(IRuntimeState state)
    {
        Type part = state.GetType();
        foreach (Type type in part.GetInterfaces().Prepend(part))
        {
            if (
                !type.IsAssignableTo(typeof(IRuntimeState))
                || type.GetCustomAttribute<CategoryAttribute>(inherit: false) is not { } category
            )
                continue;

            ImmutableArray<RuntimeProperty> properties =
            [
                .. type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(property =>
                        property is { GetMethod.IsPublic: true }
                        && property.GetIndexParameters().Length == 0
                        && property.GetCustomAttribute<BrowsableAttribute>() is not { Browsable: false }
                    )
                    .Select(property => new RuntimeProperty(
                        property.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? property.Name,
                        property
                    )),
            ];

            return new RuntimeState(category.Category, state, type, properties);
        }

        throw new InvalidOperationException(
            $"{part.Name} is an IRuntimeState with no [Category] on its class or on an interface of it."
        );
    }

    /// <summary>
    /// The value of each property of <paramref name="state"/> that the console can set, as JSON. One that JSON cannot
    /// hold is left out.
    /// </summary>
    private static JsonObject Capture(RuntimeState state)
    {
        JsonObject values = [];
        foreach (RuntimeProperty property in state.Properties)
        {
            if (!property.IsSettable)
                continue;

            Result<JsonElement> json = Json.Write(property.Info.GetValue(state.Value), property.Info.PropertyType);
            if (json.Ok)
                values[property.Name] = JsonNode.Parse(json.Value.GetRawText());
        }

        return values;
    }

    /// <summary>
    /// Writes each value of <paramref name="left"/> back into the property of <paramref name="state"/> of that name.
    /// A property that is gone, or that can no longer take the value, is skipped with a line in the log.
    /// </summary>
    private static void Restore(RuntimeState state, JsonObject left)
    {
        foreach ((string name, JsonNode? value) in left)
        {
            if (state.Find(name) is not { IsSettable: true } property)
            {
                Log.Info($"{state.Category}.{name} is not set again: the runtime state has no such property now.");
                continue;
            }

            Result<object> read = Json.Read(
                JsonSerializer.SerializeToElement(value, Json.Options),
                property.Info.PropertyType
            );
            if (read.Ok)
                property.Info.SetValue(state.Value, read.Value);
            else
                Log.Info($"{state.Category}.{name} is not set again: {read.Error}");
        }
    }
}

/// <summary>
/// A part with an <see cref="IRuntimeState"/>: its <paramref name="Category"/>, the part, the <paramref name="Type"/>
/// that has the category, and the properties that the console shows.
/// </summary>
internal sealed record RuntimeState(
    string Category,
    IRuntimeState Value,
    Type Type,
    ImmutableArray<RuntimeProperty> Properties
)
{
    /// <summary>
    /// The property that <paramref name="name"/> names, in any case; null when the state has none.
    /// </summary>
    public RuntimeProperty? Find(string name) =>
        Properties.FirstOrDefault(property => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// A property of an <see cref="IRuntimeState"/>, by the name that the console gives it.
/// </summary>
internal sealed record RuntimeProperty(string Name, PropertyInfo Info)
{
    /// <summary>
    /// Whether the console can write it: it has a public setter.
    /// </summary>
    public bool IsSettable => Info.SetMethod is { IsPublic: true };
}
