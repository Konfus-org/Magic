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
    public static Command CreateCommand(World world, Threads threads, TimeProvider time)
    {
        Parameter<string> until = new("until", "How many frames pass first, or seconds as 10s, or loaded");

        return new Command(
            "wait",
            "Waits for a number of frames, seconds ending in s, a loaded world or the first drawn frame",
            (arguments, _) => WaitAsync(arguments.Get(until))
        )
        {
            Parameters = [until],
        };

        async Task<Result<JsonObject?>> WaitAsync(string until)
        {
            if (until == "loaded")
                return await WaitWhileAsync(() => world.IsLoading || world.Domains.IsEmpty).ConfigureAwait(false);

            bool isSeconds = until.EndsWith('s', StringComparison.Ordinal);
            string amount = isSeconds ? until[..^1] : until;
            if (
                !double.TryParse(amount, NumberStyles.Float, CultureInfo.InvariantCulture, out double count)
                || count < 0
            )
            {
                return Result.Failure(
                    $"wait takes a number of frames, a number of seconds ending in s, loaded or drawn, not '{until}'."
                );
            }

            long start = time.GetTimestamp();
            int framesLeft = (int)count;
            Func<bool> isWaiting = isSeconds
                ? () => time.GetElapsedTime(start).TotalSeconds < count
                : () => framesLeft-- > 0;

            return await WaitWhileAsync(isWaiting).ConfigureAwait(false);
        }

        // Each wait looks one time in a frame of the game.
        async Task<Result<JsonObject?>> WaitWhileAsync(Func<bool> isWaiting)
        {
            while (isWaiting())
            {
                await threads.EnterNext(EngineThread.Game);
            }

            return Command.Done;
        }
    }
}
