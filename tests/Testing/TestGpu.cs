using Magic.Debugging;
using Magic.Graphics.Steps;
using Magic.Worlds;

namespace Magic.Testing;

/// <summary>
/// The frames of the render thread for the tests of what Core holds on the GPU, which update at a time.
/// </summary>
public static class TestGpu
{
    /// <summary>
    /// The frame of the render thread at the time <paramref name="sec"/>.
    /// </summary>
    public static RenderFrame CreateFrame(double sec) =>
        new(
            new Frame
            {
                Index = 0,
                AppSec = sec,
                AppDeltaSec = 0,
                SimSec = sec,
                SimDeltaSec = 0,
            },
            null,
            null,
            new RenderState(new Log(new FakeTime()))
        );
}
