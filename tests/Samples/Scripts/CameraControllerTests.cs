using System.Numerics;
using Magic.Ecs;
using Magic.Input;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Samples.Code.Scripts;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Samples.Tests.Scripts;

/// <summary>
/// A camera that the keyboard moves and the mouse turns.
/// </summary>
public sealed class CameraControllerTests
{
    [Theory]
    [InlineData(Control.KeyW, 0, 2)]
    [InlineData(Control.KeyS, 0, -2)]
    [InlineData(Control.KeyD, 2, 0)]
    [InlineData(Control.KeyA, -2, 0)]
    public void AKeyMovesTheCameraInRealTimeWhileTheWorldIsPaused(Control key, float x, float z)
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity camera = world.Entities.Create([new Transform(), default(ScriptContainer)]);
        FakeInput input = new();
        input.Press(key);
        CameraController controller = new(input) { MetresPerSec = 4 };

        controller.Update(run.CreateNextFrame(deltaSec: 0.5) with { SimDeltaSec = 0 }, camera, world);

        Assert.Equal(new Vector3(x, 0, z), world.Entities.Get<Transform>(camera).Position, Near.Compare);
    }

    [Fact]
    public void TheCameraMovesTheWayItFaces()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Quaternion facesRight = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        Entity camera = world.Entities.Create([new Transform { Rotation = facesRight }, default(ScriptContainer)]);
        FakeInput input = new();
        input.Press(Control.KeyW);
        CameraController controller = new(input) { MetresPerSec = 4 };

        controller.Update(run.CreateNextFrame(deltaSec: 1), camera, world);

        Assert.Equal(new Vector3(4, 0, 0), world.Entities.Get<Transform>(camera).Position, Near.Compare);
    }

    [Fact]
    public void ShiftMovesTheCameraFaster()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity camera = world.Entities.Create([new Transform(), default(ScriptContainer)]);
        FakeInput input = new();
        input.Press(Control.KeyW);
        input.Press(Control.KeyLeftShift);
        CameraController controller = new(input) { MetresPerSec = 4, FastFactor = 3 };

        controller.Update(run.CreateNextFrame(deltaSec: 1), camera, world);

        Assert.Equal(new Vector3(0, 0, 12), world.Entities.Get<Transform>(camera).Position, Near.Compare);
    }

    [Fact]
    public void TheMouseTurnsTheCameraWithTheRightButtonDown()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity camera = world.Entities.Create([new Transform(), default(ScriptContainer)]);
        FakeInput input = new() { [Control.MouseMotionX] = CreateMotion(45) };
        input.Press(Control.MouseRight);
        CameraController controller = new(input) { DegreesPerPixel = 2 };

        controller.Update(run.CreateNextFrame(deltaSec: 1), camera, world);

        Vector3 forward = Vector3.Transform(Vector3.UnitZ, world.Entities.Get<Transform>(camera).Rotation);
        Assert.Equal(Vector3.UnitX, forward, Near.Compare);
    }

    [Fact]
    public void TheMouseDoesNotTurnTheCameraWithTheRightButtonUp()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Entity camera = world.Entities.Create([new Transform(), default(ScriptContainer)]);
        FakeInput input = new() { [Control.MouseMotionX] = CreateMotion(45) };
        CameraController controller = new(input) { DegreesPerPixel = 2 };

        controller.Update(run.CreateNextFrame(deltaSec: 1), camera, world);

        Assert.Equal(Quaternion.Identity, world.Entities.Get<Transform>(camera).Rotation);
    }

    [Fact]
    public void ACameraThatLooksDownDoesNotRollWhenItTurns()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Quaternion looksDown = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 6);
        Entity camera = world.Entities.Create([new Transform { Rotation = looksDown }, default(ScriptContainer)]);
        FakeInput input = new()
        {
            [Control.MouseMotionX] = CreateMotion(40),
            [Control.MouseMotionY] = CreateMotion(20),
        };
        input.Press(Control.MouseRight);
        CameraController controller = new(input) { DegreesPerPixel = 1 };

        controller.Update(run.CreateNextFrame(deltaSec: 1), camera, world);

        // Its right stays level: 40 degrees about the way up, and nothing about the way it faces.
        Vector3 right = Vector3.Transform(Vector3.UnitX, world.Entities.Get<Transform>(camera).Rotation);
        Assert.Equal(new Vector3(0.7660444f, 0, -0.6427876f), right, Near.Compare);
    }

    [Fact]
    public void TheFirstInputTakesTheSpinOffTheCamera()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        AssetHandle<Script> spin = new(7);
        ScriptContainer scripts = default;
        scripts.Add(spin);
        Entity camera = world.Entities.Create([new Transform(), scripts]);
        FakeInput input = new();
        input.Press(Control.KeyW);
        CameraController controller = new(input) { Spin = spin };

        controller.Update(run.CreateNextFrame(deltaSec: 1), camera, world);

        Assert.False(world.Entities.Get<ScriptContainer>(camera).Has(spin));
    }

    [Fact]
    public void TheSpinStaysOnTheCameraWithNoInput()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        AssetHandle<Script> spin = new(7);
        ScriptContainer scripts = default;
        scripts.Add(spin);
        Entity camera = world.Entities.Create([new Transform(), scripts]);
        CameraController controller = new(new FakeInput()) { Spin = spin };

        controller.Update(run.CreateNextFrame(deltaSec: 1), camera, world);

        Assert.True(world.Entities.Get<ScriptContainer>(camera).Has(spin));
    }

    [Fact]
    public void ARunWithNoInputGemLeavesTheCameraAsItIs()
    {
        using TestRun run = new(FakeEcs.Register);
        World world = run.Get<World>();
        Transform start = new() { Position = new Vector3(1, 2, 3) };
        Entity camera = world.Entities.Create([start, default(ScriptContainer)]);
        CameraController controller = new(run.Get<IInput>());

        controller.Update(run.CreateNextFrame(deltaSec: 1), camera, world);

        Assert.Equal(start, world.Entities.Get<Transform>(camera));
    }

    // The mouse, moved by the pixels in this frame.
    private static ControlState CreateMotion(float pixels) =>
        new(pixels, IsDown: false, WasPressed: false, WasReleased: false);
}
