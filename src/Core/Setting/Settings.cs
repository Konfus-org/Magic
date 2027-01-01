using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Setting;

/// <summary>
/// The settings of the gems: what a developer or a player configures about each gem while the game runs, kept for the
/// next run of the project.
/// </summary>
/// <remarks>
/// <para>
/// A gem's settings are a <c>sealed class</c> of settable properties, each with its default and a doc comment. The gem
/// names the JSON type of the class and the category of its keys in its registration, as
/// <c>gem.Settings(JsonTypes.Default.GemSettings, "Rendering.Shadows")</c>, and its parts take the settings from the
/// services. Code that changes a setting writes the property of that class. The CLI and <c>--configure</c> reach
/// each property by its key, the category and the name, through <see cref="All"/>. The properties are those of the JSON
/// type, so the class must be in the JSON context of its assembly. <see cref="RestartAttribute"/> and
/// <see cref="NotSavedAttribute"/> mark a property.
/// </para>
/// <para>
/// The store keeps one table of overrides for each project: each value that differs from its default, by key. A gem is
/// made with its defaults, then the overrides. When a gem ends, its values go back into the table, so a gem made again
/// after a restart runs with what it ran with. <see cref="SaveAsync"/> writes the table, less
/// the properties that are not saved (<see cref="SettingProperty.IsSaved"/>), to <c>Settings.json</c> in the user's
/// folder of the project (<see cref="Folders.RelativeToUser"/>), and the next run reads it.
/// </para>
/// <para>
/// A part that the gem makes itself, such as the window, is only listed: the gem names the type whose properties the
/// CLI reaches. Its properties with no public setter are read-only, and none of its values is saved. When the run
/// restarts, the part gets the values that the last run left after it is made, so read them in a hook.
/// </para>
/// <para>
/// A change is written on the same object, one property at a time, on the game thread. The render thread can read one
/// old value and one new value. Use the store on the game thread, or while no frame runs.
/// </para>
/// </remarks>
public sealed class Settings
{
    private readonly App _app;

    private readonly IFileSystem _files;

    private readonly Folders _folders;

    // The format of Core's own types. The file is in it, as the store outlives the run: the table holds each value
    // of a gem as JSON already, written with the format of the run that made the gem.
    private readonly JsonFormat _coreJson;

    // Whether a new value of a setting that requires a restart restarts the run.
    private readonly bool _canRestart;

    private readonly Log _log;

    private readonly List<Registered> _registered = [];

    private readonly List<SettingProperty> _all = [];

    // The overrides by key, in a table for each project, by its name.
    private readonly Dictionary<string, Dictionary<string, JsonElement>> _overrides = [];

    // Each value of --configure given before a project opened, until a gem with the key is made.
    private readonly Dictionary<string, string> _givenAtLaunch = [with(StringComparer.OrdinalIgnoreCase)];

    // The keys that are not saved: the table keeps them, but the file does not.
    private readonly HashSet<string> _notSaved = [with(StringComparer.OrdinalIgnoreCase)];

    internal Settings(App app, IFileSystem files, Folders folders, JsonFormat coreJson, bool canRestart, Log log)
    {
        _app = app;
        _files = files;
        _folders = folders;
        _coreJson = coreJson;
        _canRestart = canRestart;
        _log = log;
    }

    /// <summary>
    /// Each property of the settings of each gem that runs, in the order that the gems were made.
    /// </summary>
    public IReadOnlyList<SettingProperty> All => _all;

    /// <summary>
    /// Writes the overrides of the open project, less the properties that are not saved, to its settings file, and logs
    /// the outcome.
    /// </summary>
    /// <remarks>
    /// A project with no overrides has no file.
    /// </remarks>
    public async Task<Result> SaveAsync(CancellationToken cancel)
    {
        const string NoProject = "no project is open, and settings are saved per project.";
        if (_app.Project is not { } project)
        {
            _log.Error($"The settings were not saved: {NoProject}");

            return Result.Failure(NoProject);
        }

        // Taken on the game thread, before the write leaves it.
        foreach (Registered registered in _registered)
        {
            Capture(registered);
        }

        SortedDictionary<string, JsonElement> saved = [with(StringComparer.Ordinal)];
        foreach ((string key, JsonElement value) in GetOverrides())
        {
            if (!_notSaved.Contains(key))
                saved[key] = value;
        }

        string file = GetFile(project);
        Result written = Result.Success();
        if (saved.Count > 0)
        {
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(saved, _coreJson.Indented);
            written = await _files.WriteBytesAsync(file, json, cancel).ConfigureAwait(false);
        }
        else if (_files.FileExists(file))
            written = _files.Delete(file);

        if (written.Ok)
            _log.Info($"Saved the settings to {file}.");
        else
            _log.Error($"The settings were not saved: {written.Error}");

        return written;
    }

    /// <summary>
    /// Finds the setting with the key <paramref name="key"/>, such as <c>Rendering.Gpu</c>, in any case, or says why
    /// there is none.
    /// </summary>
    public Result<SettingProperty> Find(string key) =>
        _all.Find(property => IsKey(property, key)) is { } found
            ? Result.Success(found)
            : Result.Failure($"no gem that the project lists declares the setting {key}.");

    // The command line gives its values before a project opens, when no gem runs: each waits for the gem with its key.
    internal void Configure(string key, string text) => _givenAtLaunch[key] = text;

    // Call it after the gems are made.
    internal void ReportUnknownKeys()
    {
        foreach (string key in _givenAtLaunch.Keys.Order(StringComparer.Ordinal))
        {
            _log.Error(
                $"--configure {key} was not set: no gem that the project lists has the setting {key}; query settings lists them."
            );
        }

        _givenAtLaunch.Clear();
    }

    // Settings that the store makes: the defaults, then the overrides, then the values given at launch. The
    // subscription ends them: their values go back into the table. json is the format of the run.
    internal (TSettings Settings, Subscription Registered) Register<TSettings>(
        JsonFormat json,
        JsonTypeInfo<TSettings> jsonType,
        string category,
        Func<Log, TSettings> create
    )
        where TSettings : class
    {
        TSettings settings = create(_log);

        return (settings, Register(json, settings, create(_log), jsonType, category));
    }

    // A part that its gem makes, such as the window: it gets the values that the last run left, and none is saved. The
    // properties are those of the JSON type of TSettings, which may be an interface of the part.
    internal Subscription Register<TSettings>(
        JsonFormat json,
        TSettings part,
        JsonTypeInfo<TSettings> jsonType,
        string category
    )
        where TSettings : class => Register(json, part, defaults: null, jsonType, category);

    private static bool IsKey(SettingProperty property, string key) =>
        property.Key.Equals(key, StringComparison.OrdinalIgnoreCase);

    // Lists the members of the JSON type that can be read, each under its key, and gives them their values.
    private Subscription Register(
        JsonFormat json,
        object part,
        object? defaults,
        JsonTypeInfo jsonType,
        string category
    )
    {
        Type type = part.GetType();
        List<SettingProperty> properties =
        [
            .. jsonType
                .Properties.Where(member => member.Get is not null)
                .Select(member => new SettingProperty(_app, json, part, defaults, member, category, _canRestart, _log)),
        ];
        foreach (Registered other in _registered)
        {
            if (other.Properties.Find(property => properties.Exists(mine => IsKey(mine, property.Key))) is { } clash)
            {
                _log.Error(
                    $"{GemName.Get(other.Part)} and {GemName.Get(type)} both have the setting {clash.Key}, so {type.Name} cannot be reached."
                );

                return Subscription.None;
            }
        }

        // The table is taken now, as the project may change before the gem ends.
        Dictionary<string, JsonElement> overrides = GetOverrides();
        foreach (SettingProperty property in properties)
        {
            GiveValue(json, property, overrides);
        }

        Registered registered = new(type, json, properties, overrides);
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

    // Gives the property its override and the value given at launch, which wins. An override that cannot be read is
    // left out, with a warning, and goes from the table.
    private void GiveValue(JsonFormat json, SettingProperty property, Dictionary<string, JsonElement> overrides)
    {
        if (property.IsReadOnly)
            return;

        if (overrides.TryGetValue(property.Key, out JsonElement kept))
        {
            Result<object> read = json.Read(kept, property.Type);
            if (read.Ok)
                property.Load(read.Value);
            else if (kept.ValueKind == JsonValueKind.Null && property.CanBeNull)
            {
                // The format takes JSON's null as no value, but it is the value of a property that was set to null.
                property.Load(null);
            }
            else
            {
                overrides.Remove(property.Key);
                _log.Warn($"{property.Key} is not set again: what was saved or set is not one now: {read.Error}");
            }
        }

        if (_givenAtLaunch.Remove(property.Key, out string? text))
        {
            Result<object> given = ValueText.Parse(json, property.Type, ValueText.Split(text));
            if (given.Ok)
                property.Load(given.Value);
            else
                _log.Error($"--configure {property.Key}={text} was not set: {given.Error}");
        }
    }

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
            ? _coreJson.Read<Dictionary<string, JsonElement>>(bytes.Value)
            : Result.Failure(bytes.Error);
        if (!read.Ok)
        {
            _log.Warn($"{file} was not read, so the settings start at their defaults: {read.Error}");

            return overrides;
        }

        foreach ((string key, JsonElement value) in read.Value)
        {
            overrides[key] = value;
        }

        return overrides;
    }

    // For settings that the store made, it keeps only each value that differs from its default.
    private void Capture(Registered registered)
    {
        foreach (SettingProperty property in registered.Properties)
        {
            if (property.IsReadOnly)
                continue;

            Result<JsonElement> value = registered.Json.Write(property.Value, property.Type);
            if (!value.Ok)
            {
                _log.Warn($"{property.Key} is not kept: {value.Error}");

                continue;
            }

            if (
                property.HasDefault
                && registered.Json.Write(property.Default, property.Type) is { Ok: true } fallback
                && JsonElement.DeepEquals(value.Value, fallback.Value)
            )
            {
                registered.Overrides.Remove(property.Key);
            }
            else
                registered.Overrides[property.Key] = value.Value;
        }
    }

    private string GetFile(Project project) => _folders.RelativeToUser(project.Name, "Settings.json");

    private sealed record Registered(
        Type Part,
        JsonFormat Json,
        List<SettingProperty> Properties,
        Dictionary<string, JsonElement> Overrides
    );
}
