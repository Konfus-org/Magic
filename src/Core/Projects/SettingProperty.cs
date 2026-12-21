using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json.Serialization;
using Magic.Debugging;

namespace Magic.Projects;

/// <summary>
/// One property of the settings of a gem that runs, as <see cref="Settings.All"/> lists it.
/// </summary>
public sealed class SettingProperty
{
    private readonly App _app;
    private readonly object _owner;
    private readonly Lazy<ImmutableDictionary<string, string>> _summaries;

    internal SettingProperty(
        App app,
        object owner,
        PropertyInfo property,
        string category,
        bool isSaved,
        Lazy<ImmutableDictionary<string, string>> summaries
    )
    {
        _app = app;
        _owner = owner;
        _summaries = summaries;
        Property = property;
        Category = category;
        Key = $"{category}.{property.Name}";
        IsSaved = isSaved;
        IsReadOnly = property.SetMethod is not { IsPublic: true };
        RequiresRestart = property.IsDefined(typeof(RequireRestartAttribute));
    }

    /// <summary>
    /// The category and the name, as <c>Rendering.Resolution</c>: what the console and <c>--configure</c> call it.
    /// </summary>
    public string Key { get; }

    /// <summary>
    /// The <see cref="System.ComponentModel.CategoryAttribute"/> of the property, else of its class or the interface of
    /// it that has one.
    /// </summary>
    public string Category { get; }

    public string Name => Property.Name;

    public Type Type => Property.PropertyType;

    /// <summary>
    /// False for a property with <see cref="JsonIgnoreAttribute"/>, and for each property of a part that its gem
    /// makes, such as the window: those only last while the process runs.
    /// </summary>
    public bool IsSaved { get; }

    /// <summary>
    /// Whether the property has no public setter, so only the gem changes it.
    /// </summary>
    public bool IsReadOnly { get; }

    /// <summary>
    /// Whether the gem reads the property only when it is made (<see cref="RequireRestartAttribute"/>).
    /// </summary>
    public bool RequiresRestart { get; }

    /// <summary>
    /// The doc comment of the property, on one line; empty when the gem has no doc file.
    /// </summary>
    public string Summary => _summaries.Value.GetValueOrDefault(Name, string.Empty);

    /// <summary>
    /// The value that the gem runs with. When <see cref="RequiresRestart"/>, a new value that differs logs a warning.
    /// It then restarts the run, except in a Release build, where it applies at the next start.
    /// </summary>
    /// <exception cref="ArgumentException">If the value is not a <see cref="Type"/>.</exception>
    /// <exception cref="InvalidOperationException">If the property <see cref="IsReadOnly"/>.</exception>
    public object? Value
    {
        get => Property.GetValue(_owner);
        set
        {
            if (IsReadOnly)
                throw new InvalidOperationException($"{Key} is read-only.");

            object? old = Property.GetValue(_owner);
            Property.SetValue(_owner, value);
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

    internal PropertyInfo Property { get; }

    // A Release build, which a player runs, does not restart under the player.
    private static bool RestartsOnChange =>
#if RELEASE
        false;
#else
        true;
#endif

    // For the start of a gem: it does not restart the run.
    internal void Load(object? value) => Property.SetValue(_owner, value);
}
