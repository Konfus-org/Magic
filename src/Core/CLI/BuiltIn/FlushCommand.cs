using Magic.Graphics;
using Magic.Graphics.Graph;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>flush</c>: frees what the run keeps and does not need, so that a measure of memory starts from what the run uses.
/// </summary>
internal static class FlushCommand
{
    public static Command CreateCommand(RenderGraph graph, World world, Threads threads, FrameHandoff frames) =>
        new(
            "flush",
            "Forgets what the renderers keep from the frames before, and frees the memory that the run holds and does not use",
            async (_, cancel) =>
            {
                graph.Gpu?.Unload();
                await threads.Enter(EngineThread.Game);
                world.Flush();

                // The collection waits for the next frame that the render thread draws, which unloads what the flush
                // asked it to unload. One collection that compacts then gives back what nothing holds.
                await frames.WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);

                return Command.Done;
            }
        );
}
