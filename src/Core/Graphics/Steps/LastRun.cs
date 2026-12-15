using Magic.Graphics.Worlds;

namespace Magic.Graphics.Steps;

/// <summary>
/// The frame in which a render step last did a part of its work, as the count of the world's frames
/// (<see cref="GpuWorld.FrameCount"/>).
/// </summary>
/// <remarks>
/// A step that keeps something from frame to frame, such as a history or a map that it drew, sets it in each frame
/// that does the work. What the step keeps goes on only when the work ran in the frame before. After a gap, the step
/// makes it again. The default is frame 0, the frame before the world's first.
/// </remarks>
public readonly record struct LastRun(uint FrameCount)
{
    /// <summary>
    /// Whether the run was in the frame before the frame that <paramref name="frameCount"/> counts.
    /// </summary>
    public bool IsFrameBefore(uint frameCount) => FrameCount + 1 == frameCount;
}
