using Magic.Input;
using Magic.SdlBindings;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;
using static Magic.SdlBindings.SDL_EventType;
using static Magic.SdlBindings.SDL_GamepadAxis;
using static Magic.SdlBindings.SDL_GamepadButton;
using static Magic.SdlBindings.SDL_MouseWheelDirection;
using static Magic.SdlBindings.SDL_Scancode;
using static Magic.SdlBindings.SDL3;
using Log = Magic.Debugging.Log;

namespace Magic.SdlPlatform.Tests;

/// <summary>
/// The controls that the events of SDL and the axes of the gamepads make. A test writes the events as the platform
/// thread hands them over, and SDL is not started.
/// </summary>
public sealed class InputTests
{
    [Fact]
    public void AKeyThatGoesDownIsDownAndPressed()
    {
        using Stage stage = new();
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: true));

        stage.Update();

        Assert.Equal(new ControlState(1, IsDown: true, WasPressed: true, false), stage.Input[Control.KeyA]);
    }

    [Fact]
    public void AKeyThatIsHeldIsPressedInOneFrameOnly()
    {
        using Stage stage = new();
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: true));
        stage.Update();

        stage.Update();

        Assert.Equal(new ControlState(1, IsDown: true, WasPressed: false, false), stage.Input[Control.KeyA]);
    }

    [Fact]
    public void AKeyThatComesUpIsReleased()
    {
        using Stage stage = new();
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: true));
        stage.Update();
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: false));

        stage.Update();

        Assert.Equal(new ControlState(0, IsDown: false, false, WasReleased: true), stage.Input[Control.KeyA]);
    }

    [Fact]
    public void ATapBetweenTwoFramesIsPressedAndReleased()
    {
        using Stage stage = new();
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: true));
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: false));

        stage.Update();

        Assert.Equal(
            new ControlState(0, IsDown: false, WasPressed: true, WasReleased: true),
            stage.Input[Control.KeyA]
        );
    }

    [Fact]
    public void ARepeatOfAKeyIsIgnored()
    {
        using Stage stage = new();
        SDL_Event repeat = CreateKey(SDL_SCANCODE_A, isDown: true);
        repeat.key.repeat = true;
        stage.Send(repeat);

        stage.Update();

        Assert.False(stage.Input[Control.KeyA].IsDown);
    }

    [Fact]
    public void AMouseButtonThatGoesDownIsDown()
    {
        using Stage stage = new();
        SDL_Event click = Create(SDL_EVENT_MOUSE_BUTTON_DOWN);
        click.button.button = SDL_BUTTON_RIGHT;
        click.button.down = true;
        stage.Send(click);

        stage.Update();

        Assert.True(stage.Input[Control.MouseRight].IsDown);
    }

    [Fact]
    public void TheMotionOfAFrameAddsUpInPixelsTimesTheSensitivity()
    {
        using Stage stage = new();
        stage.Handoff.PixelDensity = 2;
        stage.Settings.MouseSensitivity = 3;
        stage.Send(CreateMotion(0, 0, 1, -2));
        stage.Send(CreateMotion(0, 0, 4, -5));

        stage.Update();

        Assert.Equal((30, -42), (stage.Input[Control.MouseMotionX].Value, stage.Input[Control.MouseMotionY].Value));
    }

    [Fact]
    public void ThePlaceOfTheMouseIsInPixels()
    {
        using Stage stage = new();
        stage.Handoff.PixelDensity = 2;
        stage.Settings.MouseSensitivity = 3;
        stage.Send(CreateMotion(10, 20, 0, 0));

        stage.Update();

        Assert.Equal((20, 40), (stage.Input[Control.MouseX].Value, stage.Input[Control.MouseY].Value));
    }

    [Fact]
    public void TheMotionEndsInTheNextFrameWithNoSmoothing()
    {
        using Stage stage = new();
        stage.Settings.MouseSmoothingSec = 0;
        stage.Send(CreateMotion(0, 0, 8, 0));
        stage.Update();

        stage.Update();

        Assert.Equal(0, stage.Input[Control.MouseMotionX].Value);
    }

    [Fact]
    public void SmoothedMotionComesInParts()
    {
        using Stage stage = new();

        // In a frame of this length, the motion comes in halves.
        const float HalfLifeSec = 0.1f;
        stage.Settings.MouseSmoothingSec = HalfLifeSec / MathF.Log(2);
        stage.Send(CreateMotion(0, 0, 8, 0));
        stage.Update(HalfLifeSec);
        float first = stage.Input[Control.MouseMotionX].Value;

        stage.Update(HalfLifeSec);

        Assert.Equal(4, first, tolerance: 0.001f);
        Assert.Equal(2, stage.Input[Control.MouseMotionX].Value, tolerance: 0.001f);
    }

    [Theory]
    [InlineData(SDL_MOUSEWHEEL_NORMAL, 3)]
    [InlineData(SDL_MOUSEWHEEL_FLIPPED, -3)]
    public void TheWheelAddsUpAndIsFlippedBackWhenTheOsFlipsIt(SDL_MouseWheelDirection direction, float expected)
    {
        using Stage stage = new();
        stage.Send(CreateWheel(1, direction));
        stage.Send(CreateWheel(2, direction));

        stage.Update();

        Assert.Equal(expected, stage.Input[Control.MouseWheelY].Value);
    }

    [Fact]
    public void TheWheelStandsStillInTheNextFrame()
    {
        using Stage stage = new();
        stage.Send(CreateWheel(1, SDL_MOUSEWHEEL_NORMAL));
        stage.Update();

        stage.Update();

        Assert.Equal(0, stage.Input[Control.MouseWheelY].Value);
    }

    [Fact]
    public void TheTextIsWhatWasTypedSinceTheLastFrame()
    {
        using Stage stage = new();
        stage.Send(Create(SDL_EVENT_TEXT_INPUT), "old");
        stage.Update();
        stage.Send(Create(SDL_EVENT_TEXT_INPUT), "n");
        stage.Send(Create(SDL_EVENT_TEXT_INPUT), "ew");

        stage.Update();

        Assert.Equal("new", stage.Input.Text);
    }

    [Fact]
    public void BlockedInputReadsAsUp()
    {
        using Stage stage = new();
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: true));
        stage.Update();

        stage.Input.IsBlocked = true;

        Assert.Equal(default, stage.Input[Control.KeyA]);
    }

    [Fact]
    public void AKeyReadsAsUpWhileATextFieldHasTheKeyboard()
    {
        using Stage stage = new();
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: true));
        stage.Update();

        stage.Input.IsKeyboardTaken = true;

        Assert.Equal(default, stage.Input[Control.KeyA]);
    }

    [Fact]
    public void TheMouseStillReadsWhileATextFieldHasTheKeyboard()
    {
        using Stage stage = new();
        stage.Send(CreateMotion(10, 0, 0, 0));
        stage.Update();

        stage.Input.IsKeyboardTaken = true;

        Assert.Equal(10, stage.Input[Control.MouseX].Value);
    }

    [Fact]
    public void AKeyThatAnotherKeyboardHoldsIsNotReleased()
    {
        using Stage stage = new();
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: true, keyboard: 1));
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: true, keyboard: 2));
        stage.Update();
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: false, keyboard: 1));

        stage.Update();

        Assert.Equal(new ControlState(1, IsDown: true, false, WasReleased: false), stage.Input[Control.KeyA]);
    }

    [Fact]
    public void OneDeviceReadsItsOwnControlsOnly()
    {
        using Stage stage = new();
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: true, keyboard: 1));
        stage.Send(CreateKey(SDL_SCANCODE_B, isDown: true, keyboard: 2));

        stage.Update();

        InputDevice second = stage.Input.Devices[1];
        Assert.Equal(
            (false, true),
            (stage.Input[second, Control.KeyA].IsDown, stage.Input[second, Control.KeyB].IsDown)
        );
    }

    [Fact]
    public void TheDevicesOfTheStartAreThere()
    {
        InputDevice keyboard = new(DeviceKind.Keyboard, 4, "Desk");
        InputDevice mouse = new(DeviceKind.Mouse, 5, "Pad");

        using Stage stage = new(keyboard, mouse);

        Assert.Equal([keyboard, mouse], stage.Input.Devices.ToArray());
    }

    [Theory]
    [InlineData(SDL_EVENT_KEYBOARD_ADDED, DeviceKind.Keyboard, "Desk", "Desk")]
    [InlineData(SDL_EVENT_MOUSE_ADDED, DeviceKind.Mouse, "Desk", "Desk")]
    [InlineData(SDL_EVENT_MOUSE_ADDED, DeviceKind.Mouse, "", "Mouse")]
    public void ADeviceThatIsPluggedInIsAddedWithItsNameOrItsKind(
        SDL_EventType type,
        DeviceKind kind,
        string name,
        string expected
    )
    {
        using Stage stage = new();
        stage.Send(CreateDevice(type, 7), name);

        stage.Update();

        Assert.Equal([new InputDevice(kind, 7, expected)], stage.Input.Devices.ToArray());
    }

    [Theory]
    [InlineData(SDL_EVENT_KEYBOARD_REMOVED, DeviceKind.Keyboard)]
    [InlineData(SDL_EVENT_MOUSE_REMOVED, DeviceKind.Mouse)]
    public void ADeviceThatIsUnpluggedGoesAndTheOthersStay(SDL_EventType type, DeviceKind kind)
    {
        InputDevice other = new(kind, 8, "Other");
        using Stage stage = new(new InputDevice(kind, 7, "Gone"), other);
        stage.Send(CreateDevice(type, 7));

        stage.Update();

        Assert.Equal([other], stage.Input.Devices.ToArray());
    }

    [Theory]
    [InlineData(SDL_EVENT_KEYBOARD_REMOVED)]
    [InlineData(SDL_EVENT_MOUSE_REMOVED)]
    public void AnEventAfterTheEndOfAnUnknownDeviceIsStillApplied(SDL_EventType type)
    {
        using Stage stage = new();
        stage.Send(CreateDevice(type, 7));
        stage.Send(CreateKey(SDL_SCANCODE_A, isDown: true));

        stage.Update();

        Assert.True(stage.Input[Control.KeyA].IsDown);
    }

    [Fact]
    public void AQuitExitsMagic()
    {
        using Stage stage = new();
        stage.Send(Create(SDL_EVENT_QUIT));

        stage.Update();

        Assert.True(stage.Run.Get<App>().Lifetime.IsCancellationRequested);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWindowThatLosesTheFocusPausesTheWorldWhenTheSettingsSaySo(bool isPausedWhenUnfocused)
    {
        using Stage stage = new();
        stage.WindowSettings.IsPausedWhenUnfocused = isPausedWhenUnfocused;
        stage.Send(Create(SDL_EVENT_WINDOW_FOCUS_LOST));

        stage.Update();

        Assert.Equal(isPausedWhenUnfocused, stage.World.IsPaused);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheWorldIsAsItWasOnceTheWindowHasTheFocusAgain(bool wasPaused)
    {
        using Stage stage = new();
        stage.WindowSettings.IsPausedWhenUnfocused = true;
        stage.World.IsPaused = wasPaused;
        stage.Send(Create(SDL_EVENT_WINDOW_FOCUS_LOST));
        stage.Send(Create(SDL_EVENT_WINDOW_FOCUS_GAINED));

        stage.Update();

        Assert.Equal(wasPaused, stage.World.IsPaused);
    }

    [Fact]
    public void AWindowThatLosesTheFocusTellsThePaceOfTheFrames()
    {
        using Stage stage = new();
        stage.Send(Create(SDL_EVENT_WINDOW_FOCUS_LOST));

        stage.Update();

        Assert.False(stage.Handoff.IsFocused);
    }

    [Fact]
    public void AStickInsideTheDeadZoneReadsAsZero()
    {
        using Stage stage = new();
        stage.Settings.StickDeadZone = 0.5f;
        stage.ConnectGamepad(7);
        stage.InputDevices.Axes[SDL_GAMEPAD_AXIS_LEFTX] = short.MaxValue * 2 / 5;

        stage.Update();

        Assert.Equal(0, stage.Input[Control.GamepadLeftX].Value);
    }

    [Theory]
    [InlineData(1, 0.5f)]
    [InlineData(2, 0.25f)]
    public void PastTheDeadZoneAStickGrowsFromZeroAlongItsCurve(float curve, float expected)
    {
        using Stage stage = new();
        stage.Settings.StickDeadZone = 0.5f;
        stage.Settings.StickCurve = curve;
        stage.ConnectGamepad(7);
        stage.InputDevices.Axes[SDL_GAMEPAD_AXIS_LEFTX] = short.MaxValue * 3 / 4;

        stage.Update();

        Assert.Equal(expected, stage.Input[Control.GamepadLeftX].Value, tolerance: 0.001f);
    }

    [Theory]
    [InlineData(SDL_GAMEPAD_AXIS_LEFTY, Control.GamepadLeftY)]
    [InlineData(SDL_GAMEPAD_AXIS_RIGHTY, Control.GamepadRightY)]
    public void AStickThatIsPushedUpIsPositive(SDL_GamepadAxis axis, Control control)
    {
        using Stage stage = new();
        stage.ConnectGamepad(7);
        stage.InputDevices.Axes[axis] = short.MinValue;

        stage.Update();

        Assert.Equal(1, stage.Input[control].Value);
    }

    [Fact]
    public void AGamepadThatConnectsIsAddedWithItsName()
    {
        using Stage stage = new();
        stage.InputDevices.Opened = Result.Success("Sofa");

        stage.ConnectGamepad(7);

        Assert.Equal([new InputDevice(DeviceKind.Gamepad, 7, "Sofa")], stage.Input.Devices.ToArray());
    }

    [Fact]
    public void AButtonOfAGamepadGoesDown()
    {
        using Stage stage = new();
        stage.ConnectGamepad(7);
        stage.Send(CreateGamepadButton(7));

        stage.Update();

        Assert.True(stage.Input[Control.GamepadSouth].IsDown);
    }

    [Fact]
    public void AGamepadThatDoesNotOpenIsNoDevice()
    {
        using Stage stage = new();
        stage.InputDevices.Opened = Result.Failure("no permission");

        stage.ConnectGamepad(7);

        Assert.Empty(stage.Input.Devices.ToArray());
    }

    [Fact]
    public void AGamepadThatDoesNotOpenWarnsWithTheReason()
    {
        using Stage stage = new();
        stage.InputDevices.Opened = Result.Failure("no permission");

        stage.ConnectGamepad(7);

        Assert.Contains(
            stage.Run.Logged.Messages,
            static line => line.Contains("no permission", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void AGamepadThatGoesIsClosed()
    {
        using Stage stage = new();
        stage.ConnectGamepad(7);
        stage.Send(CreateGamepad(SDL_EVENT_GAMEPAD_REMOVED, 7));

        stage.Update();

        Assert.Equal([7u], stage.InputDevices.Closed);
    }

    [Fact]
    public void AGamepadThatGoesIsNoDeviceOfTheInput()
    {
        using Stage stage = new();
        stage.ConnectGamepad(7);
        stage.Send(CreateGamepad(SDL_EVENT_GAMEPAD_REMOVED, 7));

        stage.Update();

        Assert.Empty(stage.Input.Devices.ToArray());
    }

    private static SDL_Event Create(SDL_EventType type)
    {
        SDL_Event created = default;
        created.type = (uint)type;

        return created;
    }

    private static SDL_Event CreateKey(SDL_Scancode scancode, bool isDown, uint keyboard = 1)
    {
        SDL_Event key = Create(isDown ? SDL_EVENT_KEY_DOWN : SDL_EVENT_KEY_UP);
        key.key.scancode = scancode;
        key.key.down = isDown;
        key.key.which = keyboard;

        return key;
    }

    private static SDL_Event CreateMotion(float x, float y, float deltaX, float deltaY)
    {
        SDL_Event motion = Create(SDL_EVENT_MOUSE_MOTION);
        motion.motion.x = x;
        motion.motion.y = y;
        motion.motion.xrel = deltaX;
        motion.motion.yrel = deltaY;

        return motion;
    }

    private static SDL_Event CreateWheel(float y, SDL_MouseWheelDirection direction)
    {
        SDL_Event wheel = Create(SDL_EVENT_MOUSE_WHEEL);
        wheel.wheel.y = y;
        wheel.wheel.direction = direction;

        return wheel;
    }

    // The start or the end of a keyboard or a mouse, whose events are alike.
    private static SDL_Event CreateDevice(SDL_EventType type, uint id)
    {
        SDL_Event device = Create(type);
        if (type is SDL_EVENT_KEYBOARD_ADDED or SDL_EVENT_KEYBOARD_REMOVED)
            device.kdevice.which = id;
        else
            device.mdevice.which = id;

        return device;
    }

    private static SDL_Event CreateGamepad(SDL_EventType type, uint id)
    {
        SDL_Event gamepad = Create(type);
        gamepad.gdevice.which = id;

        return gamepad;
    }

    private static SDL_Event CreateGamepadButton(uint gamepad)
    {
        SDL_Event press = Create(SDL_EVENT_GAMEPAD_BUTTON_DOWN);
        press.gbutton.which = gamepad;
        press.gbutton.button = (byte)SDL_GAMEPAD_BUTTON_SOUTH;
        press.gbutton.down = true;

        return press;
    }

    // An input with devices that the test holds, in a run that gives it the app and the world.
    private sealed class Stage : Disposable
    {
        public Stage(params ReadOnlySpan<InputDevice> plugged)
        {
            Run = new TestRun();
            Track(Run);
            InputDevices = new FakeInputDevices([.. plugged]);
            Input = new Input(InputDevices, Handoff, WindowSettings, Settings, Run.Get<App>(), World, Run.Get<Log>());
        }

        public TestRun Run { get; }

        public World World => Run.Get<World>();

        public WindowHandoff Handoff { get; } = new(true);

        public WindowSettings WindowSettings { get; } = new();

        public InputSettings Settings { get; } = new();

        public FakeInputDevices InputDevices { get; }

        public Input Input { get; }

        public void Send(SDL_Event sent, string text = "") => Handoff.Events.Writer.TryWrite((sent, text));

        public void Update(float deltaSec = 0) => Input.Update(Run.CreateNextFrame(deltaSec));

        // Runs a frame in which the gamepad connects.
        public void ConnectGamepad(uint id)
        {
            Send(CreateGamepad(SDL_EVENT_GAMEPAD_ADDED, id));
            Update();
        }
    }

    // The devices of the OS, of which each gamepad has the same axes.
    private sealed class FakeInputDevices(IReadOnlyList<InputDevice> plugged) : IInputDevices
    {
        private readonly List<uint> _closed = [];

        public Dictionary<SDL_GamepadAxis, short> Axes { get; } = [];

        // What the open of a gamepad gives: its name, or why it did not open.
        public Result<string> Opened { get; set; } = Result.Success("Gamepad");

        public IReadOnlyList<uint> Closed => _closed;

        public IReadOnlyList<InputDevice> GetKeyboardsAndMice() => plugged;

        public Result<string> OpenGamepad(uint id) => Opened;

        public void CloseGamepad(uint id) => _closed.Add(id);

        public short GetAxis(uint id, SDL_GamepadAxis axis) => Axes.GetValueOrDefault(axis);
    }
}
