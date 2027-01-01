using System.Drawing;
using System.Linq;
using System.Numerics;
using Magic.Ecs;
using Magic.Resources.Components;
using Magic.Testing;
using Xunit;

namespace Magic.ImGuiDebugUI.Tests;

/// <summary>
/// The cameras that draw into the window, and the pixel where each shows text at a place in the world.
/// </summary>
public sealed class WindowCameraTests
{
    private static readonly Size _window = new(200, 100);

    [Fact]
    public void APointStraightAheadIsInTheCenterOfTheSection()
    {
        // Turned a quarter about +Y, the camera looks along +X.
        Transform eye = new()
        {
            Position = new Vector3(1, 2, 3),
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2),
        };

        Vector2? pixel = WindowCamera.Place([Create(ScreenSection.BottomRight, eye)], 0, new Vector3(11, 2, 3));

        AssertNear(new Vector2(150, 75), pixel);
    }

    [Fact]
    public void APointUpAndToTheRightIsAboveAndRightOfTheCenter()
    {
        // The view is 90 degrees high and twice as wide as high, so at 10 m it reaches 10 m up and 20 m to the right.
        Vector2? pixel = WindowCamera.Place([Create(ScreenSection.Full)], 0, new Vector3(10, 5, 10));

        AssertNear(new Vector2(150, 25), pixel);
    }

    [Theory]
    [InlineData(0, 0, -10)] // Behind the camera.
    [InlineData(0, 0, 51)] // Too far away.
    [InlineData(-21, 0, 10)] // Outside the view, on each side.
    [InlineData(21, 0, 10)]
    [InlineData(0, -11, 10)]
    [InlineData(0, 11, 10)]
    public void APointThatTheCameraDoesNotShowHasNoPixel(float x, float y, float z)
    {
        Vector2? pixel = WindowCamera.Place([Create(ScreenSection.Full)], 0, new Vector3(x, y, z));

        Assert.Null(pixel);
    }

    [Fact]
    public void APointUnderTheSectionOfALaterCameraIsCovered()
    {
        WindowCamera[] cameras = [Create(ScreenSection.Full), Create(ScreenSection.TopRight)];

        Vector2? pixel = WindowCamera.Place(cameras, 0, new Vector3(10, 5, 10));

        Assert.Null(pixel);
    }

    [Fact]
    public void TheSectionOfAnEarlierCameraCoversNothing()
    {
        WindowCamera[] cameras = [Create(ScreenSection.Full), Create(ScreenSection.TopRight)];

        Vector2? pixel = WindowCamera.Place(cameras, 1, new Vector3(0, 0, 10));

        AssertNear(new Vector2(150, 25), pixel);
    }

    [Fact]
    public void TheCamerasOfTheFullWindowComeBeforeTheSections()
    {
        using TestRun run = new(FakeEcs.Register);
        IEcs ecs = run.Get<IEcs>();
        ReadOnlySpan<ScreenSection> sections = [ScreenSection.Left, ScreenSection.Full, ScreenSection.Right];
        foreach (ScreenSection section in sections)
        {
            ecs.Create([new Transform(), CreateCamera(section)]);
        }

        List<WindowCamera> cameras = [];

        WindowCamera.FindAll(ecs, _window, cameras);

        Assert.Equal(
            [new Rectangle(0, 0, 200, 100), new Rectangle(0, 0, 100, 100), new Rectangle(100, 0, 100, 100)],
            cameras.Select(static camera => camera.Section)
        );
    }

    private static WindowCamera Create(ScreenSection section) => Create(section, new Transform());

    private static WindowCamera Create(ScreenSection section, Transform eye)
    {
        Camera camera = CreateCamera(section);

        return new WindowCamera(eye, camera, camera.Target.GetWindowSection(_window));
    }

    private static Camera CreateCamera(ScreenSection section) =>
        new()
        {
            FieldOfView = 90,
            Target = new CameraTarget { Section = section },
        };

    private static void AssertNear(Vector2 expected, Vector2? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(0, Vector2.Distance(expected, actual.Value), 0.01f);
    }
}
