using Magic.Input;
using Xunit;

namespace Magic.Tests.Input;

/// <summary>
/// The device of a control, and the place of the control on it.
/// </summary>
public sealed class ControlExtensionsTests
{
    [Theory]
    [InlineData(Control.KeyRightSuper, DeviceKind.Keyboard)]
    [InlineData(Control.MouseWheelY, DeviceKind.Mouse)]
    public void DeviceKindIsTheDeviceThatHasTheControl(Control control, DeviceKind expected)
    {
        DeviceKind kind = control.DeviceKind;

        Assert.Equal(expected, kind);
    }

    [Fact]
    public void IndexCountsTheControlsOfOneDevice()
    {
        int index = Control.MouseMiddle.Index;

        Assert.Equal(1, index);
    }
}
