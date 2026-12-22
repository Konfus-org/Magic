using System.CommandLine;
using Magic.Graphics;
using Magic.Worlds;

namespace Magic.CommandLine;

/// <summary>
/// <c>flush</c>: frees what the run keeps and does not need, so that a measure of memory starts from what the run uses.
/// </summary>
internal static class FlushCommand
{
    internal static Command Create(Rendering rendering, World world)
    {
        Command command = new(
            "flush",
            "Forgets what the renderers keep from the frames before, and frees the memory that the run holds and does not use"
        );
        command.SetAction(
            async (_, cancel) =>
            {
                rendering.Flush();
                await world.FlushAsync(cancel).ConfigureAwait(false);

                // The collection waits for the next frame that the render thread draws, which unloads what the flush
                // asked it to unload. One collection that compacts then gives back what nothing holds.
                await rendering.Frames.WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
        );

        return command;
    }
}
