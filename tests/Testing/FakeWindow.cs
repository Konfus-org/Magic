using System.Drawing;
using Magic.Media;
using Magic.Platform;

namespace Magic.Testing;

/// <summary>
/// A window that nobody sees, so that a run has one.
/// </summary>
public sealed class FakeWindow(Size size) : IWindow
{
    public string Title { get; set; } = string.Empty;

    public AssetHandle<Icon> Icon { get; set; }

    public int Width => size.Width;

    public int Height => size.Height;

    public float DisplayScale => 1;

    public WindowHandle Handle => default;
}
