namespace Magic.Input;

/// <summary>
/// Reads every input device that the player uses in one way.
/// </summary>
/// <remarks>
/// <para>
/// A device is a set of controls. Every control has a value and is down, pressed or released like a button. Thus a
/// key, a trigger and a stick axis read the same, and an action can bind to any of them by name.
/// </para>
/// <para>
/// The provider updates it in its update hook, before the gems that use it, because they are made after it. It does
/// not change for the rest of the frame. Read it only on the game thread, in Update, FixedUpdate or LateUpdate. Copy
/// what Render needs.
/// </para>
/// </remarks>
public interface IInput
{
    /// <summary>
    /// The devices connected now, in the order they connected.
    /// </summary>
    ReadOnlySpan<InputDevice> Devices { get; }

    /// <summary>
    /// The characters typed in this frame, in order, for a text field.
    /// </summary>
    /// <remarks>
    /// The keyboard layout and the input method make these characters.
    /// </remarks>
    string Text { get; }

    /// <summary>
    /// Whether a text field has the keyboard.
    /// </summary>
    /// <remarks>
    /// While it is true, each control of a keyboard reads as up and at zero, so what the user types does not also steer
    /// the game. <see cref="Text"/> does not change. A UI that has text fields sets it each frame. To read the keys
    /// itself, it sets it to false first. A key that is down when this changes gets no press and no release for the
    /// change: it only reads as up, or as down again.
    /// </remarks>
    bool IsKeyboardTaken { get; set; }

    /// <summary>
    /// Whether every control of every device reads as up and at zero, for each reader, the UI too.
    /// </summary>
    /// <remarks>
    /// Set it while the game must not move, such as while an error report captures. <see cref="Text"/> does not change.
    /// A control that is down when this changes gets no press and no release for the change: it only reads as up, or as
    /// down again.
    /// </remarks>
    bool IsBlocked { get; set; }

    /// <summary>
    /// The state of a control, combined over every device that has it.
    /// </summary>
    /// <remarks>
    /// It is down while it is down on any device. Its value is the one with the largest magnitude.
    /// </remarks>
    ControlState this[Control control] { get; }

    /// <summary>
    /// The state of a control on one device, or all zero if the device is gone or does not have the control.
    /// </summary>
    ControlState this[InputDevice device, Control control] { get; }
}

// For a run with no gem that provides the input: no device, and each control reads as up and at zero.
internal sealed class NoInput : IInput
{
    public ReadOnlySpan<InputDevice> Devices => [];

    public string Text => string.Empty;

    public bool IsKeyboardTaken { get; set; }

    public bool IsBlocked { get; set; }

    public ControlState this[Control control] => default;

    public ControlState this[InputDevice device, Control control] => default;
}
