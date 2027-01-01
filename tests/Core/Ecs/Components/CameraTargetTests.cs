using System.Drawing;
using Magic.Resources.Components;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The pixels of the window that a camera draws into.
/// </summary>
public sealed class CameraTargetTests
{
    [Theory]
    [InlineData(ScreenSection.Full, 0, 0, 5, 3)]
    [InlineData(ScreenSection.TopLeft, 0, 0, 2, 1)]
    [InlineData(ScreenSection.TopRight, 2, 0, 3, 1)]
    [InlineData(ScreenSection.BottomLeft, 0, 1, 2, 2)]
    [InlineData(ScreenSection.BottomRight, 2, 1, 3, 2)]
    [InlineData(ScreenSection.Top, 0, 0, 5, 1)]
    [InlineData(ScreenSection.Bottom, 0, 1, 5, 2)]
    [InlineData(ScreenSection.Left, 0, 0, 2, 3)]
    [InlineData(ScreenSection.Right, 2, 0, 3, 3)]
    public void TheSectionsOfAWindowOfAnOddSizeLeaveOutNoPixel(
        ScreenSection section,
        int x,
        int y,
        int width,
        int height
    )
    {
        CameraTarget target = new() { Section = section };

        Rectangle pixels = target.GetWindowSection(new Size(5, 3));

        Assert.Equal(new Rectangle(x, y, width, height), pixels);
    }
}
