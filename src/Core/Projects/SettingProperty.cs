using System.Linq;
using System.Text.Json.Serialization.Metadata;
using Magic.Debugging;

namespace Magic.Projects;

/// <summary>
/// One property of the settings of a gem that runs, as <see cref="Settings.All"/> lists it.
/// </summary>
public sealed class SettingProperty
{
    private readonly App _app;
    private readonly object _owner;
    private readonly JsonPropertyInfo _member;

    internal SettingProperty(App app, object owner, JsonPropertyInfo member, SettingsKeys keys, bool isSaved)
    {
        _app = app;
        _owner = owner;
        _member = member;
        Category = keys.Categories.GetValueOrDefault(member.Name, keys.Category);
        Key = $"{Category}.{member.Name}";
        IsSaved = isSaved;
        RequiresRestart = keys.Restart.Contains(member.Name, StringComparer.Ordinal);
    }

    /// <summary>
    /// The category and the name, as <c>Rendering.Resolution</c>: what the console and <c>--configure</c> call it.
    /// </summary>
    public string Key { get; }

    /// <summary>
    /// The category of its <see cref="SettingsKeys"/>, or the one that the keys give the property.
    /// </summary>
    public string Category { get; }

    public string Name => _member.Name;

    public Type Type => _member.PropertyType;

    /// <summary>
    /// False for a property in <see cref="SettingsKeys.NotSaved"/>, and for each property of a part that its gem
    /// makes, such as the window: those only last while the process runs.
    /// </summary>
    public bool IsSaved { get; }

    /// <summary>
    /// Whether the property has no public setter, so only the gem changes it.
    /// </summary>
    public bool IsReadOnly => _member.Set is null;

    /// <summary>
    /// Whether the gem reads the property only when it is made (<see cref="SettingsKeys.Restart"/>).
    /// </summary>
    public bool RequiresRestart { get; }

    /// <summary>
    /// The value that the gem runs with. When <see cref="RequiresRestart"/>, a new value that differs logs a warning.
    /// It then restarts the run, except in a Release build, where it applies at the next start.
    /// </summary>
    /// <exception cref="InvalidCastException">If the value is not a <see cref="Type"/>.</exception>
    /// <exception cref="InvalidOperationException">If the property <see cref="IsReadOnly"/>.</exception>
    public object? Value
    {
        get => Read(_owner);
        set
        {
            if (_member.Set is not { } write)
                throw new InvalidOperationException($"{Key} is read-only.");

            object? old = Read(_owner);
            write(_owner, value);
            if (!RequiresRestart || Equals(old, value))
                return;

            if (!RestartsOnChange)
            {
                Log.Warn($"{Key} changed. The new value applies after a restart.");

                return;
            }

            Log.Warn($"{Key} changed, so the run restarts.");
            _app.Restart();
        }
    }

    // Whether JSON's null is a value of the property, as its nullable annotation says.
    internal bool CanBeNull => _member.IsSetNullable;

    // A Release build, which a player runs, does not restart under the player.
    private static bool RestartsOnChange =>
#if RELEASE
        false;
#else
        true;
#endif

    // The property of other settings of the same type, such as the defaults.
    internal object? Read(object settings) => _member.Get?.Invoke(settings);

    // For the start of a gem: it does not restart the run.
    internal void Load(object? value) => _member.Set?.Invoke(_owner, value);
}
