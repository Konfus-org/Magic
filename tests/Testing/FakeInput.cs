using Magic.Input;

namespace Magic.Testing;

/// <summary>
/// An input whose controls a test sets.
/// </summary>
/// <remarks>
/// It gives what it was set to, and does not apply <see cref="IsKeyboardTaken"/> and <see cref="IsBlocked"/>.
/// </remarks>
public sealed class FakeInput : IInput
{
    private readonly Dictionary<Control, ControlState> _states = [];

    public ReadOnlySpan<InputDevice> Devices => [];

    public string Text { get; set; } = string.Empty;

    public bool IsKeyboardTaken { get; set; }

    public bool IsBlocked { get; set; }

    public ControlState this[Control control]
    {
        get => _states.GetValueOrDefault(control);
        set => _states[control] = value;
    }

    public ControlState this[InputDevice device, Control control] => default;

    /// <summary>
    /// Has <paramref name="control"/> read as pressed in this frame.
    /// </summary>
    public void Press(Control control) => this[control] = new ControlState(1, IsDown: true, WasPressed: true, false);
}
