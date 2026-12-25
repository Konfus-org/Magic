using System.CommandLine;
using System.Globalization;
using Magic.Debugging;
using Magic.Graphics;
using Magic.Graphics.Graph;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>wait</c>: waits for a number of frames, seconds ending in <c>s</c> or a loaded world.
/// </summary>
/// <remarks>
/// With <c>loaded</c>, it waits until the world has content and does not load. <c>wait drawn</c> is a command under it
/// (<see cref="WaitDrawnCommand"/>).
/// </remarks>
internal static class WaitCommand
{
    /// <summary>
    /// <c>wait</c>, which runs <see cref="WaitAsync"/>.
    /// </summary>
    public static Command CreateCommand(
        World world,
        Threads threads,
        TimeProvider time,
        RenderGraph graph,
        FrameHandoff frames,
        Log log
    )
    {
        Argument<string> until = new("until")
        {
            Description = "How many frames pass first, or seconds as 10s, or loaded",
        };
        Command command = new(
            "wait",
            "Waits for a number of frames, seconds ending in s, a loaded world or the first drawn frame"
        )
        {
            until,
            WaitDrawnCommand.CreateCommand(graph, frames, log),
        };
        command.SetAction((parsed, cancel) => WaitAsync(world, threads, time, parsed.GetRequiredValue(until), log));

        return command;
    }

    private static async Task WaitAsync(World world, Threads threads, TimeProvider time, string until, Log log)
    {
        if (until == "loaded")
        {
            while (world.IsLoading || world.Domains.IsEmpty)
            {
                await threads.EnterNext(EngineThread.Game);
            }

            return;
        }

        bool isSeconds = until.EndsWith('s', StringComparison.Ordinal);
        string amount = isSeconds ? until[..^1] : until;
        if (!double.TryParse(amount, NumberStyles.Float, CultureInfo.InvariantCulture, out double count) || count < 0)
        {
            log.Error(
                $"wait takes a number of frames, a number of seconds ending in s, loaded or drawn, not '{until}'."
            );

            return;
        }

        if (isSeconds)
        {
            long start = time.GetTimestamp();
            while (time.GetElapsedTime(start).TotalSeconds < count)
            {
                await threads.EnterNext(EngineThread.Game);
            }
        }
        else
        {
            int left = (int)count;
            while (left-- > 0)
            {
                await threads.EnterNext(EngineThread.Game);
            }
        }
    }
}
