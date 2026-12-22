using System.CommandLine;
using Magic.Debugging;
using Magic.Graphics;

namespace Magic.CommandLine;

/// <summary>
/// <c>wait drawn</c>: waits until a frame of the world as it is now is drawn. It joins the <c>wait</c> of the console.
/// </summary>
internal static class WaitDrawnCommand
{
    internal static Command Create(Rendering rendering)
    {
        Command drawn = new("drawn", "Waits until a frame of the world as it is now is drawn");
        drawn.SetAction(
            async (_, cancel) =>
            {
                if (!rendering.CanPresent)
                {
                    Log.Error("wait drawn cannot finish: this run has no GPU provider.");

                    return;
                }

                await rendering.Frames.WaitUntilDrawnAsync(cancel).ConfigureAwait(false);
            }
        );

        return new Command("wait", "Waits for the run to reach a state") { drawn };
    }
}
