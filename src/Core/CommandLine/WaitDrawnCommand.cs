using System.CommandLine;
using Magic.Debugging;
using Magic.Graphics;
using Magic.Threading;

namespace Magic.CommandLine;

/// <summary>
/// <c>wait drawn</c>: waits until the first frame is drawn. It joins the <c>wait</c> of the console.
/// </summary>
internal static class WaitDrawnCommand
{
    internal static Command Create(Rendering rendering, Threads threads)
    {
        Command drawn = new("drawn", "Waits until the first frame is drawn");
        drawn.SetAction(
            async (_, _) =>
            {
                if (!rendering.CanPresent)
                {
                    Log.Error("wait drawn cannot finish: this run has no GPU provider.");

                    return;
                }

                while (rendering.FrameIndex == 0)
                {
                    await threads.EnterNext(EngineThread.Game);
                }
            }
        );

        return new Command("wait", "Waits for the run to reach a state") { drawn };
    }
}
