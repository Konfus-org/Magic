using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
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
/// writes the property of that class, which <see cref="Get{TSettings}"/> also gives. The console and
/// <c>--configure</c> reach each property by its key (<see cref="SettingsKeys"/>) through <see cref="All"/>. The
/// properties are those of the type's JSON contract, so the type must be in the JSON context of its assembly.
/// </para>
/// <para>
/// The store keeps one table of overrides for each project: each value that differs from its default, by key. A gem is
/// made with its defaults, then the overrides. When a gem ends, its values go back into the table, so a gem made again
/// after a restart runs with what it ran with. <see cref="SaveAsync"/> writes the table, less
/// the properties that are not saved (<see cref="SettingProperty.IsSaved"/>), to <c>Settings.json</c> in the user's
/// folder of the project (<see cref="UserFolders"/>), and the next run reads it.
/// </para>
/// <para>
/// Use it on the game thread, or while no frame runs.
/// </para>
/// </remarks>
public sealed class Settings
{
    private readonly App _app;

    private readonly IFileSystem _files;

    private readonly List<Registration> _registered = [];

    private readonly List<SettingProperty> _all = [];

    // The overrides by key, in a table for each project, by its name.
    private readonly Dictionary<string, Dictionary<string, JsonElement>> _overrides = [];

    // Each value of --configure given before a project opened, until a gem with the key is made.
    private readonly Dictionary<string, string> _givenAtLaunch = [with(StringComparer.OrdinalIgnoreCase)];

    // The settings that Get made and no gem has registered yet, each with how to make its defaults and the properties
    // that Get listed, which the registration takes.
    private readonly ConditionalWeakTable<object, Made> _made = [];

    // The keys that are not saved: the table keeps them, but the file does not.
    private readonly HashSet<string> _notSaved = [with(StringComparer.OrdinalIgnoreCase)];

    internal Settings(App app, IFileSystem files)
    {
        _app = app;
        _files = files;
    }

    /// <summary>
    /// Each property of the settings of each gem that runs, in the order that the gems were made.
    /// </summary>
    public IReadOnlyList<SettingProperty> All => _all;

    /// <summary>
    /// The settings that the gem with <typeparamref name="TSettings"/> runs with; with no such gem, new settings with
    /// the defaults, then the overrides, then the values given at launch. <paramref name="contract"/> is the type's
    /// JSON contract, which lists its properties.
    /// </summary>
    public TSettings Get<TSettings>(JsonTypeInfo<TSettings> contract)
        where TSettings : class, ISettings<TSettings>, new()
    {
        ArgumentNullException.ThrowIfNull(contract);
        if (_registered.Find(static registered => registered.Part is TSettings) is { } running)
            return (TSettings)running.Part;

        TSettings settings = new();
        List<SettingProperty> properties = ListProperties(settings, contract, TSettings.Keys, isMade: true);
        Apply(properties, GetOverrides());
        _made.Add(settings, new Made(static () => new TSettings(), properties));

        return settings;
    }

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

        SortedDictionary<string, JsonElement> saved = [with(StringComparer.Ordinal)];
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

    internal SettingProperty? Find(string key) => _all.Find(property => IsKey(property, key));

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

    // Puts the property back at the default of its class. Only settings that the store made have one.
    internal Result Reset(SettingProperty property)
    {
        if (property.IsReadOnly)
            return Result.Failure($"{property.Key} is read-only.");

        if (
            _registered.Find(registered => registered.Properties.Contains(property))
            is not { CreateDefaults: { } create }
        )
        {
            return Result.Failure($"{property.Key} has no default: its gem makes it and sets it.");
        }

        property.Value = property.Read(create());

        return Result.Success();
    }

    // Before a project opens, no gem runs, so a value that no part has yet waits for the gem with the key.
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

    // Call it after the gems are made.
    internal void ReportUnknownKeys()
    {
        foreach (string key in _givenAtLaunch.Keys.Order(StringComparer.Ordinal))
            Log.Error($"--configure {key} was not set: no gem has the setting {key}; query settings lists them.");

        _givenAtLaunch.Clear();
    }

    // Settings that Get made, with the keys of their type.
    internal Subscription Register<TSettings>(TSettings made, JsonTypeInfo<TSettings> contract)
        where TSettings : class, ISettings<TSettings> => Register(made, contract, TSettings.Keys);

    // A part that Get did not make, such as the window, gets its values now and is never saved. The properties are
    // those of the contract of TSettings, which may be an interface of the part.
    internal Subscription Register<TSettings>(TSettings part, JsonTypeInfo<TSettings> contract, SettingsKeys keys)
        where TSettings : class, ISettings
    {
        Type type = part.GetType();
        Made? made = _made.TryGetValue(part, out Made? found) ? found : null;
        _made.Remove(part);
        Func<ISettings>? createDefaults = made?.CreateDefaults;
        List<SettingProperty> properties = made?.Properties ?? ListProperties(part, contract, keys, isMade: false);
        foreach (Registration other in _registered)
        {
            if (other.Properties.Find(property => properties.Exists(mine => IsKey(mine, property.Key))) is { } clash)
            {
                Log.Error(
                    $"{GemName.Of(other.Part.GetType())} and {GemName.Of(type)} both have the setting {clash.Key}, so {type.Name} cannot be reached."
                );

                return new Subscription(() => { });
            }
        }

        // The table is taken now, as the project may change before the gem ends.
        Dictionary<string, JsonElement> overrides = GetOverrides();
        if (createDefaults is null)
            Apply(properties, overrides);

        Registration registered = new(part, properties, overrides, createDefaults);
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

    private static bool IsKey(SettingProperty property, string key) =>
        property.Key.Equals(key, StringComparison.OrdinalIgnoreCase);

    // For settings that the store made, it keeps only each value that differs from its default.
    private static void Capture(Registration registered)
    {
        object? defaults = registered.CreateDefaults?.Invoke();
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
                && Json.Write(property.Read(defaults), property.Type) is { Ok: true } fallback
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

    private static string GetFile(Project project) =>
        IFileSystem.Combine(UserFolders.GetProjectFolder(project), "Settings.json");

    // A value that cannot be read is left out, with a warning, and goes from the table.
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
                else if (json.ValueKind == JsonValueKind.Null && property.CanBeNull)
                {
                    // Json.Read takes JSON's null as no value, but it is the value of a property that was set to null.
                    property.Load(null);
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

    // The members of the contract that can be read, each under its key.
    private List<SettingProperty> ListProperties(
        ISettings part,
        JsonTypeInfo contract,
        SettingsKeys keys,
        bool isMade
    ) =>
        [
            .. contract
                .Properties.Where(member => member.Get is not null)
                .Select(member => new SettingProperty(
                    _app,
                    part,
                    member,
                    keys,
                    isMade && !keys.NotSaved.Contains(member.Name)
                )),
        ];

    // Reads the settings file of the open project the first time. A file that cannot be read gives none.
    private Dictionary<string, JsonElement> GetOverrides()
    {
        string name = _app.Project?.Name ?? string.Empty;
        if (_overrides.TryGetValue(name, out Dictionary<string, JsonElement>? overrides))
            return overrides;

        overrides = [with(StringComparer.OrdinalIgnoreCase)];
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

    // A part that the store made has defaults to reset to and compare with.
    private sealed record Registration(
        ISettings Part,
        List<SettingProperty> Properties,
        Dictionary<string, JsonElement> Overrides,
        Func<ISettings>? CreateDefaults
    );

    private sealed record Made(Func<ISettings> CreateDefaults, List<SettingProperty> Properties);
}
