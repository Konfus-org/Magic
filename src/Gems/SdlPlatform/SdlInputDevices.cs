using Magic.Input;
using Magic.SdlBindings;
using Magic.Utils;
using static Magic.SdlBindings.SDL3;

namespace Magic.SdlPlatform;

/// <summary>
/// The input devices through SDL3. It closes the gamepads that are still open at its end.
/// </summary>
internal sealed unsafe class SdlInputDevices : Disposable, IInputDevices
{
    private readonly SdlWindow _sdl;

    // The open gamepads, by SDL's id.
    private readonly Dictionary<uint, nint> _gamepads = [];

    internal SdlInputDevices(SdlWindow sdl)
    {
        _sdl = sdl;
        Track(CloseGamepads);
    }

    public IReadOnlyList<InputDevice> GetKeyboardsAndMice()
    {
        if (_sdl.Pointer == null)
            return [];

        List<InputDevice> devices = [];
        int keyboardsCount;
        uint* keyboards = SDL_GetKeyboards(&keyboardsCount);
        for (int i = 0; i < keyboardsCount; i++)
        {
            string name = CString.Read(SDL_GetKeyboardNameForID(keyboards[i]));
            devices.Add(new InputDevice(DeviceKind.Keyboard, keyboards[i], name));
        }

        SDL_free(keyboards);

        int miceCount;
        uint* mice = SDL_GetMice(&miceCount);
        for (int i = 0; i < miceCount; i++)
        {
            devices.Add(new InputDevice(DeviceKind.Mouse, mice[i], CString.Read(SDL_GetMouseNameForID(mice[i]))));
        }

        SDL_free(mice);

        return devices;
    }

    public Result<string> OpenGamepad(uint id)
    {
        SDL_Gamepad* gamepad = SDL_OpenGamepad(id);
        if (gamepad == null)
            return Result.Failure(Sdl.Error);

        _gamepads[id] = (nint)gamepad;

        return Result.Success(CString.Read(SDL_GetGamepadName(gamepad)));
    }

    public void CloseGamepad(uint id)
    {
        if (_gamepads.Remove(id, out nint gamepad))
            SDL_CloseGamepad((SDL_Gamepad*)gamepad);
    }

    public short GetAxis(uint id, SDL_GamepadAxis axis) => SDL_GetGamepadAxis((SDL_Gamepad*)_gamepads[id], axis);

    private void CloseGamepads()
    {
        foreach (nint gamepad in _gamepads.Values)
        {
            SDL_CloseGamepad((SDL_Gamepad*)gamepad);
        }
    }
}
