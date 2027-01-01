using Magic.Threading;
using Magic.Utils;

namespace Magic.Graphics;

// How a frame goes from the game thread to the render thread: the newest frame that the game thread published, the
// one that the render thread took, and the one that it drew.
// The game thread publishes a frame and waits until the render thread took it, so the game thread is never more than
// a frame ahead. The render thread never waits for the game thread.
internal sealed class FrameHandoff : Disposable
{
    private readonly Threads _threads;

    private readonly AutoResetEvent _taken;

    private uint _publishedFrame;

    private uint _takenFrame;

    private uint _drawnFrame;

    internal FrameHandoff(Threads threads)
    {
        _threads = threads;
        _taken = Track(new AutoResetEvent(initialState: false));
    }

    // Waits until a frame that the game thread publishes from now on is drawn, so the picture shows the world as it is
    // now.
    // It continues on the game thread. Any thread.
    public async Task WaitUntilDrawnAsync(CancellationToken cancel)
    {
        uint next = Volatile.Read(ref _publishedFrame) + 1;
        while (Volatile.Read(ref _drawnFrame) < next)
        {
            cancel.ThrowIfCancellationRequested();
            await _threads.EnterNext(EngineThread.Game);
        }
    }

    // Tells that the hooks before Render of frame ran.
    // Game thread.
    internal void Publish(uint frame) => Volatile.Write(ref _publishedFrame, frame);

    // Waits until a render frame starts with frame.
    // Game thread. The wait ends when a render frame starts with the frame, not when one ends: the game thread then
    // has the whole render frame for its next frame. A wait for the end of a render frame publishes the next frame
    // after the render thread took the old one again, so each frame draws two times.
    internal void WaitUntilTaken(uint frame)
    {
        while (Volatile.Read(ref _takenFrame) < frame)
        {
            _taken.WaitOne();
        }
    }

    // Takes the newest published frame for the render frame that starts.
    // Render thread.
    internal void Take()
    {
        Volatile.Write(ref _takenFrame, Volatile.Read(ref _publishedFrame));
        _taken.Set();
    }

    // Tells that the frame that was taken is drawn.
    // Render thread.
    internal void MarkDrawn() => Volatile.Write(ref _drawnFrame, Volatile.Read(ref _takenFrame));
}
