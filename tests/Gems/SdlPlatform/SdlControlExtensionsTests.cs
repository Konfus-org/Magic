using System.Linq;
using Magic.Input;
using Magic.SdlBindings;
using Xunit;

namespace Magic.SdlPlatform.Tests;

/// <summary>
/// The keys and buttons of SDL as the controls of Magic.
/// </summary>
public sealed class SdlControlExtensionsTests
{
    [Fact]
    public void EachControlOfAKeyboardIsOneKey()
    {
        IEnumerable<Control> controls = Enum.GetValues<SDL_Scancode>()
            .Distinct()
            .Select(static key => key.Control)
            .OfType<Control>();

        Assert.Equal(GetControls(DeviceKind.Keyboard), controls.Order());
    }

    [Theory]
    [InlineData(SDL_Scancode.SDL_SCANCODE_Q, Control.KeyQ)]
    [InlineData(SDL_Scancode.SDL_SCANCODE_0, Control.Key0)]
    [InlineData(SDL_Scancode.SDL_SCANCODE_RETURN, Control.KeyEnter)]
    [InlineData(SDL_Scancode.SDL_SCANCODE_KP_ENTER, Control.KeyNumpadEnter)]
    [InlineData(SDL_Scancode.SDL_SCANCODE_LEFT, Control.KeyLeft)]
    [InlineData(SDL_Scancode.SDL_SCANCODE_LCTRL, Control.KeyLeftCtrl)]
    [InlineData(SDL_Scancode.SDL_SCANCODE_RGUI, Control.KeyRightSuper)]
    public void AKeyIsTheControlAtItsPlace(SDL_Scancode key, Control expected) => Assert.Equal(expected, key.Control);

    [Fact]
    public void EachButtonOfAGamepadIsAnotherControlOfAGamepad()
    {
        Control[] controls =
        [
            .. Enum.GetValues<SDL_GamepadButton>()
                .Where(static button =>
                    button
                        is > SDL_GamepadButton.SDL_GAMEPAD_BUTTON_INVALID
                            and < SDL_GamepadButton.SDL_GAMEPAD_BUTTON_COUNT
                )
                .Select(static button => button.Control)
                .OfType<Control>(),
        ];

        Assert.Equal(
            (int)SDL_GamepadButton.SDL_GAMEPAD_BUTTON_COUNT,
            controls.Intersect(GetControls(DeviceKind.Gamepad)).Count()
        );
    }

    [Theory]
    [InlineData(1, Control.MouseLeft)]
    [InlineData(2, Control.MouseMiddle)]
    [InlineData(3, Control.MouseRight)]
    [InlineData(4, Control.MouseBack)]
    [InlineData(5, Control.MouseForward)]
    [InlineData(6, null)]
    public void AButtonOfAMouseIsItsControl(byte button, Control? expected) =>
        Assert.Equal(expected, SdlControlExtensions.ToMouseControl(button));

    private static IEnumerable<Control> GetControls(DeviceKind kind) =>
        Enum.GetValues<Control>().Where(control => control.DeviceKind == kind).Order();
}
