using System.Text.Json.Serialization.Metadata;
using Magic.Debugging;
using Magic.Files;
using Magic.Utils;

namespace Magic.Setting;

/// <summary>
/// One property of the settings of a gem that runs, as <see cref="Settings.All"/> lists it.
/// </summary>
public sealed class SettingProperty
{
    private readonly App _app;
    private readonly JsonDialect _json;
    private readonly object _owner;

    // Settings of the same type with the default values; null for a part that its gem makes, which has none.
    private readonly object? _defaults;

    private readonly JsonPropertyInfo _member;

    private readonly Log _log;

    internal SettingProperty(
        App app,
        JsonDialect json,
        object owner,
        object? defaults,
        JsonPropertyInfo member,
        string category,
        Log log
    )
    {
        _app = app;
        _json = json;
        _owner = owner;
        _defaults = defaults;
        _member = member;
        _log = log;
        Category = category;
        Key = $"{category}.{member.Name}";
        IsSaved = defaults is not null && !Has<NotSavedAttribute>(member);
        RequiresRestart = Has<RestartAttribute>(member);
    }

    /// <summary>
    /// The category and the name, as <c>Rendering.Resolution</c>: what the CLI and <c>--configure</c> call it.
    /// </summary>
    public string Key { get; }

    /// <summary>
    /// The category that the gem's registration gives its settings, as <c>Rendering.Shadows</c>.
    /// </summary>
    public string Category { get; }

    public string Name => _member.Name;

    public Type Type => _member.PropertyType;

    /// <summary>
    /// False for a property with <see cref="NotSavedAttribute"/>, and for each property of a part that its gem makes,
    /// such as the window: those only last while the process runs.
    /// </summary>
    public bool IsSaved { get; }

    /// <summary>
    /// Whether the property has no public setter, so only the gem changes it.
    /// </summary>
    public bool IsReadOnly => _member.Set is null;

    /// <summary>
    /// Whether the gem reads the property only when it is made (<see cref="RestartAttribute"/>).
    /// </summary>
    public bool RequiresRestart { get; }

    /// <summary>
    /// The value that the gem runs with.
    /// </summary>
    /// <remarks>
    /// When <see cref="RequiresRestart"/>, a new value that differs logs a warning. It then restarts the run, except in
    /// a Release build, where it applies at the next start.
    /// </remarks>
    /// <exception cref="InvalidCastException">If the value is not a <see cref="Type"/>.</exception>
    /// <exception cref="InvalidOperationException">If the property <see cref="IsReadOnly"/>.</exception>
    public object? Value
    {
        get => _member.Get?.Invoke(_owner);
        set
        {
            if (_member.Set is not { } write)
                throw new InvalidOperationException($"{Key} is read-only.");

            object? old = Value;
            write(_owner, value);
            if (!RequiresRestart || Equals(old, value))
                return;

            if (!RestartsOnChange)
            {
                _log.Warn($"{Key} changed. The new value applies after a restart.");

                return;
            }

            _log.Warn($"{Key} changed, so the run restarts.");
            _app.Restart();
        }
    }

    // Whether JSON's null is a value of the property, as its nullable annotation says.
    internal bool CanBeNull => _member.IsSetNullable;

    internal bool HasDefault => _defaults is not null;

    internal object? Default => _defaults is null ? null : _member.Get?.Invoke(_defaults);

    // A Release build, which a player runs, does not restart under the player.
    private static bool RestartsOnChange =>
#if RELEASE
        false;
#else
        true;
#endif

    /// <summary>
    /// Sets the value from <paramref name="words"/>, the text of a value as the CLI takes it, or returns why not.
    /// </summary>
    public Result Set(ReadOnlySpan<string> words)
    {
        if (IsReadOnly)
            return Result.Failure($"{Key} is read-only.");

        Result<object> parsed = ValueText.Parse(_json, Type, words);
        if (!parsed.Ok)
            return Result.Failure($"{Key} takes a {Type.Name}: {parsed.Error}");

        Value = parsed.Value;

        return Result.Success();
    }

    /// <summary>
    /// Puts the property back at the default of its class, or returns why not.
    /// </summary>
    /// <remarks>
    /// A part that its gem makes has no default.
    /// </remarks>
    public Result Reset()
    {
        if (IsReadOnly)
            return Result.Failure($"{Key} is read-only.");

        if (!HasDefault)
            return Result.Failure($"{Key} has no default: its gem makes it and sets it.");

        Value = Default;

        return Result.Success();
    }

    // For the start of a gem: it does not restart the run.
    internal void Load(object? value) => _member.Set?.Invoke(_owner, value);

    // The JSON type that .NET generates keeps the attributes of each property.
    private static bool Has<TAttribute>(JsonPropertyInfo member)
        where TAttribute : Attribute =>
        member.AttributeProvider?.IsDefined(typeof(TAttribute), inherit: false) ?? false;
}
