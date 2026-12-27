using Magic.Graphics;
using Magic.Graphics.Graph;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>wait drawn</c>: waits until a frame of the world as it is now is drawn, with each shader that its steps run
/// built.
/// </summary>
internal static class WaitDrawnCommand
{
    public static Command CreateCommand(RenderGraph graph, FrameHandoff frames) =>
        new(
            "wait drawn",
            "Waits until a frame of the world as it is now is drawn",
            async (_, cancel) =>
            {
                if (graph.IsBuildingShaders is null)
                    return Result.Failure("wait drawn cannot finish: this run has no GPU provider.");

                // A step leaves its passes out while a shader of it is built for the first time, so such a frame
                // does not show the world as it is. A shader that fails is an error of the frame, and ends the wait.
                do
                {
                    await frames.WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
                } while (graph.IsBuildingShaders is true);

                return Command.Done;
            }
        );
}
