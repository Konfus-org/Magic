using System.CommandLine;
using Magic.Graphics;
using Magic.Graphics.Graph;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>flush</c>: frees what the run keeps and does not need, so that a measure of memory starts from what the run uses.
/// </summary>
internal static class FlushCommand
{
    public static Command CreateCommand(RenderGraph graph, World world, FrameHandoff frames)
    {
        Command command = new(
            "flush",
            "Forgets what the renderers keep from the frames before, and frees the memory that the run holds and does not use"
        );
        command.SetAction(
            async (_, cancel) =>
            {
                graph.Unload();
                await world.FlushAsync(cancel).ConfigureAwait(false);

                // The collection waits for the next frame that the render thread draws, which unloads what the flush
                // asked it to unload. One collection that compacts then gives back what nothing holds.
                await frames.WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
        );

        return command;
    }
}
