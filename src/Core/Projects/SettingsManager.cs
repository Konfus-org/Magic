using System.Collections.Immutable;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Debugging;
using Magic.Files;
using Magic.Utils;

namespace Magic.Projects;

/// <summary>
/// The settings of the gems: what a developer or a player configures about each gem while the game runs, kept for the
/// next run of the project.
/// </summary>
/// <remarks>
/// <para>
/// A gem's settings are a class that it takes in its constructor (<see cref="ISettings"/>). Code that changes a setting
/// writes the property of that class, which <see cref="Get{TSettings}"/> also gives. The console, <c>--configure</c>
/// and the settings window reach each property by its key through <see cref="All"/>.
/// </para>
/// <para>
/// The store keeps one table of overrides for each project: each value that differs from its default, by key. A gem is
/// made with its defaults, then the overrides. When a gem ends, its values go back into the table, so a gem made again
/// after a restart or a rebuild of its code runs with what it ran with. <see cref="SaveAsync"/> writes the table, less
/// the properties that are not saved (<see cref="SettingProperty.IsSaved"/>), to <c>Settings.json</c> in the user's
/// folder of the project (<see cref="UserFolders"/>), and the next run reads it.
/// </para>
/// <para>
/// Use it on the game thread, or while no frame runs.
/// </para>
/// </remarks>
public sealed class SettingsManager
{
    private readonly App _app;
    private readonly IFileSystem _files;
    private readonly List<Registration> _registered = [];
    private readonly List<SettingProperty> _all = [];

    /// <summary>
    /// The overrides by key, in a table for each project, by its name.
    /// </summary>
    private readonly Dictionary<string, Dictionary<string, JsonElement>> _overrides = [];

    /// <summary>
    /// Each value given with <c>--configure</c> before a project opened, as text by key, until a gem with the key is
    /// made.
    /// </summary>
    private readonly Dictionary<string, string> _givenAtLaunch = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The settings that <see cref="Get(Type)"/> made and no gem has registered yet.
    /// </summary>
    private readonly ConditionalWeakTable<object, object> _made = [];

    /// <summary>
    /// The key of each property that was listed and is not saved, so the table keeps it but the file does not.
    /// </summary>
    private readonly HashSet<string> _notSaved = new(StringComparer.OrdinalIgnoreCase);

    internal SettingsManager(App app, IFileSystem files)
    {
        _app = app;
        _files = files;
    }

    /// <summary>
    /// Each property of the settings of each gem that runs, in the order that the gems were made.
    /// </summary>
    public IReadOnlyList<SettingProperty> All => _all;

    /// <summary>
    /// The settings that the gem with <typeparamref name="TSettings"/> runs with; with no such gem, what it would get.
    /// </summary>
    public TSettings Get<TSettings>()
        where TSettings : ISettings => (TSettings)Get(typeof(TSettings));

    /// <summary>
    /// Writes the overrides of the open project, less the properties that are not saved, to its settings file, and
    /// logs the outcome. A project with no overrides has no file.
    /// </summary>
    public async Task<Result> SaveAsync(CancellationToken cancel)
    {
        if (_app.Project is not { } project)
        {
            Log.Error("The settings were not saved: no project is open, and settings are saved per project.");

            return Result.Failure("no project is open, and settings are saved per project.");
        }

        // Taken on the game thread, before the write leaves it.
        foreach (Registration registered in _registered)
            Capture(registered);

        SortedDictionary<string, JsonElement> saved = new(StringComparer.Ordinal);
        foreach ((string key, JsonElement value) in GetOverrides())
        {
            if (!_notSaved.Contains(key))
                saved[key] = value;
        }

        string file = GetFile(project);
        Result written;
        if (saved.Count > 0)
            written = await _files
                .WriteAsync(file, JsonSerializer.SerializeToUtf8Bytes(saved, Json.Indented), cancel)
                .ConfigureAwait(false);
        else
            written = _files.FileExists(file) ? _files.Delete(file) : Result.Success();
        if (written.Ok)
            Log.Info($"Saved the settings to {file}.");
        else
            Log.Error($"The settings were not saved: {written.Error}");

        return written;
    }

    /// <summary>
    /// Whether the store makes <paramref name="type"/> for its gem: a class with a public constructor that takes
    /// nothing. The store only lists the other parts, which their gem makes.
    /// </summary>
    internal static bool CanMake(Type type) =>
        type is { IsClass: true, IsAbstract: false } && type.GetConstructor(Type.EmptyTypes) is not null;

    /// <summary>
    /// The property that <paramref name="key"/> names, or null when no gem that runs has it.
    /// </summary>
    internal SettingProperty? Find(string key) => _all.Find(property => IsKey(property, key));

    /// <summary>
    /// Sets the property that <paramref name="key"/> names to <paramref name="words"/>, as <see cref="ValueText"/>
    /// reads them for its type, or returns why not.
    /// </summary>
    internal Result Set(string key, ReadOnlySpan<string> words)
    {
        if (Find(key) is not { } property)
            return Result.Failure($"no gem has the setting {key}; query settings lists them.");

        if (property.IsReadOnly)
            return Result.Failure($"{property.Key} is read-only.");

        Result<object> parsed = ValueText.Parse(property.Type, words);
        if (!parsed.Ok)
            return Result.Failure($"{key} takes a {property.Type.Name}: {parsed.Error}");

        property.Value = parsed.Value;

        return Result.Success();
    }

    /// <summary>
    /// Sets <paramref name="key"/> to <paramref name="text"/>, given with <c>--configure</c>, and logs an error when it
    /// is not set. Before a project opens, no gem runs, so a value that no part has yet waits for the gem with the key.
    /// </summary>
    internal void Configure(string key, string text)
    {
        if (_app.Project is null && Find(key) is null)
        {
            _givenAtLaunch[key] = text;

            return;
        }

        Result set = Set(key, ValueText.Split(text));
        if (!set.Ok)
            Log.Error($"--configure {key}={text} was not set: {set.Error}");
    }

    /// <summary>
    /// Logs, once the gems are made, each value given at launch that none of them has, and forgets them.
    /// </summary>
    internal void ReportUnknownKeys()
    {
        foreach (string key in _givenAtLaunch.Keys.Order(StringComparer.Ordinal))
            Log.Error($"--configure {key} was not set: no gem has the setting {key}; query settings lists them.");

        _givenAtLaunch.Clear();
    }

    /// <summary>
    /// <see cref="Get{TSettings}"/> of a type known only at run time, as the services hand it to a gem's constructor.
    /// </summary>
    /// <remarks>
    /// A new one is made with its defaults, then the overrides, then the values given at launch. A value that cannot
    /// be read stays at its default, with a warning, and goes from the table.
    /// </remarks>
    internal object Get(Type type)
    {
        if (_registered.Find(registered => type.IsInstanceOfType(registered.Part)) is { } running)
            return running.Part;

        if (!CanMake(type))
            throw new InvalidOperationException($"{type.Name} is made by its gem, which has not started.");

        if (FindCategory(type) is not { } found)
            throw new InvalidOperationException(FormatNoCategory(type));

        object settings = CreateDefaults(type);
        Apply(ListProperties(settings, found, isMade: true), GetOverrides());
        _made.Add(settings, settings);

        return settings;
    }

    /// <summary>
    /// Lists <paramref name="part"/>, a part of a gem, until the gem ends and disposes the subscription. Then its
    /// values go back into the overrides.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A part that <see cref="Get(Type)"/> did not make, such as the window, gets the values that the last part of its
    /// category left now, after its gem's constructor. Its values are never saved.
    /// </para>
    /// <para>
    /// A part without a category, or with a key that another part has, is not listed, with an error: the gem runs by
    /// it, but the console and the tools cannot reach it.
    /// </para>
    /// </remarks>
    internal Subscription Register(ISettings part)
    {
        Type type = part.GetType();
        if (FindCategory(type) is not { } found)
        {
            Log.Error(FormatNoCategory(type));

            return new Subscription(() => { });
        }

        bool isMade = _made.Remove(part);
        List<SettingProperty> properties = ListProperties(part, found, isMade);
        foreach (Registration other in _registered)
        {
            if (other.Properties.Find(property => properties.Exists(mine => IsKey(mine, property.Key))) is { } clash)
            {
                Log.Error(
                    $"{GemRegistry.GetGemName(other.Part.GetType())} and {GemRegistry.GetGemName(type)} both have the setting {clash.Key}, so {type.Name} cannot be reached."
                );

                return new Subscription(() => { });
            }
        }

        // The table is taken now, as the project may change before the gem ends.
        Dictionary<string, JsonElement> overrides = GetOverrides();
        if (!isMade)
            Apply(properties, overrides);

        Registration registered = new(part, properties, overrides, isMade);
        _registered.Add(registered);
        _all.AddRange(properties);
        _notSaved.UnionWith(properties.Where(property => !property.IsSaved).Select(property => property.Key));

        return new Subscription(() =>
        {
            Capture(registered);
            _registered.Remove(registered);
            _all.RemoveAll(properties.Contains);
        });
    }

    private static object CreateDefaults(Type type) =>
        Activator.CreateInstance(type) ?? throw new InvalidOperationException($"{type.Name} was not made.");

    /// <summary>
    /// The type that gives <paramref name="type"/> its category, the class or an interface of it, and the category.
    /// </summary>
    private static (Type Type, string Category)? FindCategory(Type type)
    {
        foreach (Type each in type.GetInterfaces().Prepend(type))
        {
            if (
                each != typeof(ISettings)
                && each.IsAssignableTo(typeof(ISettings))
                && each.GetCustomAttribute<CategoryAttribute>(inherit: false) is { } category
            )
            {
                return (each, category.Category);
            }
        }

        return null;
    }

    private static bool IsKey(SettingProperty property, string key) =>
        property.Key.Equals(key, StringComparison.OrdinalIgnoreCase);

    private static string FormatNoCategory(Type type) =>
        $"{GemRegistry.GetGemName(type)}'s {type.Name} has no [Category] on its class or on an interface of it, which the keys of its settings start with.";

    /// <summary>
    /// Writes into the table of <paramref name="registered"/> each value that can be set: for settings that the store
    /// made, only each that differs from its default.
    /// </summary>
    private static void Capture(Registration registered)
    {
        object? defaults = registered.IsMade ? CreateDefaults(registered.Part.GetType()) : null;
        foreach (SettingProperty property in registered.Properties)
        {
            if (property.IsReadOnly)
                continue;

            Result<JsonElement> value = Json.Write(property.Value, property.Type);
            if (!value.Ok)
            {
                Log.Warn($"{property.Key} is not kept: {value.Error}");
                continue;
            }

            if (
                defaults is not null
                && Json.Write(property.Property.GetValue(defaults), property.Type) is { Ok: true } fallback
                && JsonElement.DeepEquals(value.Value, fallback.Value)
            )
            {
                registered.Overrides.Remove(property.Key);
            }
            else
            {
                registered.Overrides[property.Key] = value.Value;
            }
        }
    }

    /// <summary>
    /// Writes the overrides, then the values given at launch, into each of <paramref name="properties"/> that can be
    /// set. A value that cannot be read is left out, with a warning, and goes from the table.
    /// </summary>
    private void Apply(List<SettingProperty> properties, Dictionary<string, JsonElement> overrides)
    {
        foreach (SettingProperty property in properties)
        {
            if (property.IsReadOnly)
                continue;

            if (overrides.TryGetValue(property.Key, out JsonElement json))
            {
                Result<object> read = Json.Read(json, property.Type);
                if (read.Ok)
                {
                    property.Load(read.Value);
                }
                else
                {
                    overrides.Remove(property.Key);
                    Log.Warn($"{property.Key} is not set again: what was saved or set is not one now: {read.Error}");
                }
            }

            if (_givenAtLaunch.Remove(property.Key, out string? text))
            {
                Result<object> given = ValueText.Parse(property.Type, ValueText.Split(text));
                if (given.Ok)
                    property.Load(given.Value);
                else
                    Log.Error($"--configure {property.Key}={text} was not set: {given.Error}");
            }
        }
    }

    /// <summary>
    /// The public properties of the type that gives <paramref name="part"/> its category.
    /// </summary>
    private List<SettingProperty> ListProperties(object part, (Type Type, string Category) found, bool isMade)
    {
        Lazy<ImmutableDictionary<string, string>> summaries = new(() => DocComments.ReadSummaries(_files, found.Type));

        return
        [
            .. found
                .Type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property =>
                    property is { GetMethod.IsPublic: true } && property.GetIndexParameters().Length == 0
                )
                .Select(property => new SettingProperty(
                    _app,
                    part,
                    property,
                    property.GetCustomAttribute<CategoryAttribute>()?.Category ?? found.Category,
                    isMade && !property.IsDefined(typeof(JsonIgnoreAttribute)),
                    summaries
                )),
        ];
    }

    /// <summary>
    /// The overrides of the open project, read from its settings file the first time.
    /// </summary>
    /// <remarks>
    /// A file that cannot be read gives none, with a warning.
    /// </remarks>
    private Dictionary<string, JsonElement> GetOverrides()
    {
        string name = _app.Project?.Name ?? string.Empty;
        if (_overrides.TryGetValue(name, out Dictionary<string, JsonElement>? overrides))
            return overrides;

        overrides = new(StringComparer.OrdinalIgnoreCase);
        _overrides[name] = overrides;
        if (_app.Project is not { } project)
            return overrides;

        string file = GetFile(project);
        if (!_files.FileExists(file))
            return overrides;

        Result<byte[]> bytes = _files.ReadBytes(file);
        Result<Dictionary<string, JsonElement>> read = bytes.Ok
            ? Json.Read<Dictionary<string, JsonElement>>(bytes.Value)
            : Result.Failure(bytes.Error);
        if (!read.Ok)
        {
            Log.Warn($"{file} was not read, so the settings start at their defaults: {read.Error}");

            return overrides;
        }

        foreach ((string key, JsonElement value) in read.Value)
            overrides[key] = value;

        return overrides;
    }

    private string GetFile(Project project) =>
        _files.Combine(UserFolders.GetProjectFolder(_files, project), "Settings.json");

    /// <summary>
    /// A part that runs, its properties, the table of the project it was made in, and whether the store made it.
    /// </summary>
    private sealed record Registration(
        ISettings Part,
        List<SettingProperty> Properties,
        Dictionary<string, JsonElement> Overrides,
        bool IsMade
    );
}
