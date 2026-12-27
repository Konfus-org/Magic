using Magic.Input;
using Magic.SdlBindings;
using Magic.Utils;

namespace Magic.SdlPlatform;

/// <summary>
/// The input devices of the OS, which <see cref="Input"/> reads.
/// </summary>
/// <remarks>
/// Game thread.
/// </remarks>
internal interface IInputDevices
{
    /// <summary>
    /// The keyboards and the mice that are plugged in now; none when headless.
    /// </summary>
    /// <remarks>
    /// Those plugged in later arrive as events. A device that gives no name has an empty one.
    /// </remarks>
    IReadOnlyList<InputDevice> GetKeyboardsAndMice();

    /// <summary>
    /// Opens the gamepad with SDL's <paramref name="id"/>, which an event named, and gives its name.
    /// </summary>
    Result<string> OpenGamepad(uint id);

    void CloseGamepad(uint id);

    /// <summary>
    /// Where a stick or a trigger of an open gamepad stands now, in SDL's range: from -32768 to 32767.
    /// </summary>
    short GetAxis(uint id, SDL_GamepadAxis axis);
}
