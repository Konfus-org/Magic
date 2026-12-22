using System.CommandLine;
using Magic.Graphics;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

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
            (_, _) =>
            {
                rendering.Flush();

                return world.FlushAsync(CancellationToken.None);
            }
        );

        return command;
    }
}
