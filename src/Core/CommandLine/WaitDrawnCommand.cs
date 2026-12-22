using System.CommandLine;
using Magic.Debugging;
using Magic.Graphics;
using Magic.Graphics.Graph;

namespace Magic.CommandLine;

/// <summary>
/// <c>wait drawn</c>: waits until a frame of the world as it is now is drawn. It joins the <c>wait</c> of the console.
/// </summary>
internal static class WaitDrawnCommand
{
    internal static Command Create(RenderGraph graph, FrameHandoff frames)
    {
        Command drawn = new("drawn", "Waits until a frame of the world as it is now is drawn");
        drawn.SetAction(
            async (_, cancel) =>
            {
                if (graph.Gpu is null)
                {
                    Log.Error("wait drawn cannot finish: this run has no GPU provider.");

                    return;
                }

                await frames.WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
            }
        );

        return new Command("wait", "Waits for the run to reach a state") { drawn };
    }
}
