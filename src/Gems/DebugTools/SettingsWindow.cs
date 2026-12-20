using System.Globalization;
using System.Linq;
using System.Reflection;
using Magic.Debugging;
using Magic.Graphics.Output;
using Magic.Projects;
using Magic.Threading;

namespace Magic.DebugTools;

/// <summary>
/// A window of every gem's settings, under a header per category, each with a control for its type.
/// </summary>
/// <remarks>
/// A control is a checkbox, a dragged number, a choice of an enum's values, or a number per part of a size or vector. A
/// change is set at once, and the setting's summary shows while the mouse rests on the control. A setting that restarts
/// the run says so, and is set only when its button is clicked. Save writes the settings for this user and project.
/// </remarks>
internal sealed class SettingsWindow(IDebugUI ui, Settings settings, DebugViews debugViews)
{
    /// <summary>
    /// The categories in the order their first setting is listed, gathered each frame drawn.
    /// </summary>
    private readonly List<string> _categories = [];

    /// <summary>
    /// What each setting's row draws with, by key, made the first time it shows.
    /// </summary>
    private readonly Dictionary<string, Row> _rows = [];

    /// <summary>
    /// The values chosen for settings that restart the run, by key, until they are applied.
    /// </summary>
    private readonly Dictionary<string, object> _pending = [];

    /// <summary>
    /// Draws the window while <paramref name="isOpen"/>; false once its close button is clicked.
    /// </summary>
    public bool Draw(bool isOpen)
    {
        if (!isOpen)
            return false;

        ui.BeginWindow("Settings", ref isOpen, scrollable: true);
        if (ui.Button("Save"))
            settings.SaveAsync(CancellationToken.None).FireAndForget();

        ui.Tooltip("Saves the settings that differ from their defaults, for this user and project.");

        // A category can have settings in several gems, so its rows are gathered under one header.
        IReadOnlyList<SettingProperty> all = settings.All;
        _categories.Clear();
        foreach (SettingProperty setting in all)
        {
            if (!_categories.Contains(setting.Category))
                _categories.Add(setting.Category);
        }

        foreach (string category in _categories)
        {
            if (!ui.Header(category))
                continue;

            foreach (SettingProperty setting in all)
            {
                if (setting.Category == category)
                    DrawRow(setting);
            }
        }

        ui.EndWindow();

        return isOpen;
    }

    private static bool IsNumber(Type type) => Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal;

    private static Row CreateRow(SettingProperty setting)
    {
        string name = setting.Name;
        string label = setting.RequiresRestart ? $"{name} (restarts)##{setting.Key}" : $"{name}##{setting.Key}";
        bool isStruct = setting.Type is { IsValueType: true, IsPrimitive: false, IsEnum: false };
        Part[] parts = isStruct
            ?
            [
                .. setting
                    .Type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(property =>
                        property.SetMethod is { IsPublic: true }
                        && property.GetIndexParameters().Length == 0
                        && IsNumber(property.PropertyType)
                    )
                    .Select(property => new Part(
                        $"{name} {property.Name}##{setting.Key}.{property.Name}",
                        property.PropertyType,
                        property.GetValue,
                        property.SetValue
                    )),
            ]
            : [];

        return new Row(
            label,
            setting.Type.IsEnum ? Enum.GetNames(setting.Type) : [],
            setting.Type.IsEnum ? Enum.GetValues(setting.Type) : Array.Empty<object>(),
            parts,
            $"Apply {name} and restart##{setting.Key}",
            setting.IsReadOnly
                ? $"{name}: only its gem sets it; the console's query {setting.Key} reads it"
                : $"{name}: a {setting.Type.Name}, set with the console's set {setting.Key}"
        );
    }

    private static object ToNumber(float value, Type type) =>
        Convert.ChangeType(value, type, CultureInfo.InvariantCulture);

    /// <summary>
    /// Draws a setting's control, and its button while a value that restarts the run waits.
    /// </summary>
    private void DrawRow(SettingProperty setting)
    {
        if (!_rows.TryGetValue(setting.Key, out Row? row))
        {
            row = CreateRow(setting);
            _rows[setting.Key] = row;
        }

        object? value = _pending.GetValueOrDefault(setting.Key) ?? setting.Value;
        if (setting.Category == nameof(DebugViews) && setting.Name == nameof(DebugViews.Shown))
        {
            DrawDebugView(setting, row, value);

            return;
        }

        if (Edit(setting, row, value) is { } changed)
        {
            if (setting.RequiresRestart)
                _pending[setting.Key] = changed;
            else
                setting.Value = changed;
        }

        if (_pending.TryGetValue(setting.Key, out object? pending) && ui.Button(row.ApplyLabel))
        {
            _pending.Remove(setting.Key);
            setting.Value = pending;
        }
    }

    private void DrawDebugView(SettingProperty setting, Row row, object? value)
    {
        var views = debugViews.All;
        string[] options = ["Final", .. views.Select(view => view.Summary)];
        Guid? shown = value is Guid id ? id : null;
        int index = 0;
        for (int i = 0; i < views.Length; i++)
        {
            if (views[i].Id == shown)
                index = i + 1;
        }

        if (ui.Choice(row.Label, ref index, options))
            setting.Value = index == 0 ? null : views[index - 1].Id;

        ShowSummary(setting);
    }

    /// <summary>
    /// Draws the control for <paramref name="value"/>, with the setting's summary as its tooltip.
    /// </summary>
    /// <returns>The value it was changed to, or null when unchanged.</returns>
    private object? Edit(SettingProperty setting, Row row, object? value)
    {
        switch (value)
        {
            // A read-only value, and a value of a type with no control, show as text.
            case var _ when setting.IsReadOnly:
            default:
                ui.Label(row.ReadOnlyLabel);
                ShowSummary(setting);

                return null;

            case bool isOn:
                bool changed = ui.Checkbox(row.Label, ref isOn);
                ShowSummary(setting);

                return changed ? isOn : null;

            case Enum:
                int index = Array.IndexOf(row.Values, value);
                bool chosen = ui.Choice(row.Label, ref index, row.Names);
                ShowSummary(setting);

                return chosen ? row.Values.GetValue(index) : null;

            case not null when IsNumber(setting.Type):
                float number = Convert.ToSingle(value, CultureInfo.InvariantCulture);
                bool dragged = ui.Number(row.Label, ref number);
                ShowSummary(setting);

                return dragged ? ToNumber(number, setting.Type) : null;

            case not null when row.Parts.Length > 0:
                // The value is the setting's own boxed copy, so its parts are set in place.
                bool isPartChanged = false;
                foreach (Part part in row.Parts)
                {
                    float partNumber = Convert.ToSingle(part.Get(value), CultureInfo.InvariantCulture);
                    if (ui.Number(part.Label, ref partNumber))
                    {
                        part.Set(value, ToNumber(partNumber, part.Type));
                        isPartChanged = true;
                    }

                    ShowSummary(setting);
                }

                return isPartChanged ? value : null;
        }
    }

    private void ShowSummary(SettingProperty setting)
    {
        if (setting.Summary.Length > 0)
            ui.Tooltip(setting.Summary);
    }

    /// <summary>
    /// A number of a struct setting, as a size's width: its label, its type, and how it is read and set on the boxed
    /// value.
    /// </summary>
    private sealed record Part(string Label, Type Type, Func<object, object?> Get, Action<object, object?> Set);

    /// <summary>
    /// What a setting's row draws with: its control's label, an enum's names and values, a struct's parts, its apply
    /// button's label, and the line of a setting that is read-only or of a type with no control.
    /// </summary>
    private sealed record Row(
        string Label,
        string[] Names,
        Array Values,
        Part[] Parts,
        string ApplyLabel,
        string ReadOnlyLabel
    );
}
