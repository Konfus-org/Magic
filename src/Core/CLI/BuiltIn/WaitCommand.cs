using System.Globalization;
using System.Text.Json.Nodes;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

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
    public static Command CreateCommand(World world, Threads threads, TimeProvider time)
    {
        Parameter<string> until = new("until", "How many frames pass first, or seconds as 10s, or loaded");

        return new Command(
            "wait",
            "Waits for a number of frames, seconds ending in s, a loaded world or the first drawn frame",
            (arguments, _) => WaitAsync(world, threads, time, arguments.Get(until))
        )
        {
            Parameters = [until],
        };
    }

    private static async Task<Result<JsonObject?>> WaitAsync(
        World world,
        Threads threads,
        TimeProvider time,
        string until
    )
    {
        if (until == "loaded")
        {
            while (world.IsLoading || world.Domains.IsEmpty)
            {
                await threads.EnterNext(EngineThread.Game);
            }

            return Command.Done;
        }

        bool isSeconds = until.EndsWith('s', StringComparison.Ordinal);
        string amount = isSeconds ? until[..^1] : until;
        if (!double.TryParse(amount, NumberStyles.Float, CultureInfo.InvariantCulture, out double count) || count < 0)
        {
            return Result.Failure(
                $"wait takes a number of frames, a number of seconds ending in s, loaded or drawn, not '{until}'."
            );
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

        return Command.Done;
    }
}
