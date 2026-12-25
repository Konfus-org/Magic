using System.CommandLine;
using Magic.Debugging;
using Magic.Graphics;
using Magic.Graphics.Graph;

namespace Magic.CommandLine;

/// <summary>
/// <c>wait drawn</c>: waits until a frame of the world as it is now is drawn, with each shader that its steps run
/// built.
/// </summary>
/// <remarks>
/// It joins the <c>wait</c> of the CLI.
/// </remarks>
internal static class WaitDrawnCommand
{
    internal static Command Create(RenderGraph graph, FrameHandoff frames, Log log)
    {
        Command drawn = new("drawn", "Waits until a frame of the world as it is now is drawn");
        drawn.SetAction(
            async (_, cancel) =>
            {
                if (graph.Gpu is not { } gpu)
                {
                    log.Error("wait drawn cannot finish: this run has no GPU provider.");

                    return;
                }

                // A step leaves its passes out while a shader of it is built for the first time, so such a frame
                // does not show the world as it is. A shader that fails is an error of the frame, and ends the wait.
                do
                {
                    await frames.WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
                } while (gpu.IsBuildingShaders);
            }
        );

        return new Command("wait", "Waits for the run to reach a state") { drawn };
    }
}
