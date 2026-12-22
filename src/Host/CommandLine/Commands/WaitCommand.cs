using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using Magic.CommandLine.Services;
using Magic.Debugging;
using Magic.Graphics;
using Magic.Threading;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>wait</c>: waits for a number of frames, seconds ending in <c>s</c>, a loaded world or the first drawn frame.
/// </summary>
/// <remarks>
/// With <c>loaded</c>, it waits until the world has content and does not load. With <c>drawn</c>, it waits until the
/// first frame is drawn.
/// </remarks>
internal sealed class WaitCommand(World world, Threads threads, Rendering rendering) : ICommandPump
{
    private TaskCompletionSource<bool>? _nextFrame;

    public async Task WaitAsync(string until)
    {
        if (until == "loaded")
        {
            while (world.IsLoading || world.Domains.IsEmpty)
            {
                await NextFrameAsync().ConfigureAwait(false);
                await threads.Enter(EngineThread.Game);
            }

            return;
        }

        if (until == "drawn")
        {
            if (!rendering.CanPresent)
            {
                Log.Error("wait drawn cannot finish: this run has no GPU provider.");

                return;
            }

            while (rendering.FrameIndex == 0)
            {
                await NextFrameAsync().ConfigureAwait(false);
                await threads.Enter(EngineThread.Game);
            }

            return;
        }

        bool isSeconds = until.EndsWith('s', StringComparison.Ordinal);
        string amount = isSeconds ? until[..^1] : until;
        if (!double.TryParse(amount, NumberStyles.Float, CultureInfo.InvariantCulture, out double count) || count < 0)
        {
            Log.Error(
                $"wait takes a number of frames, a number of seconds ending in s, loaded or drawn, not '{until}'."
            );

            return;
        }

        if (isSeconds)
        {
            long end = Stopwatch.GetTimestamp() + (long)(count * Stopwatch.Frequency);
            while (Stopwatch.GetTimestamp() < end)
            {
                await NextFrameAsync().ConfigureAwait(false);
                await threads.Enter(EngineThread.Game);
            }
        }
        else
        {
            int left = (int)count;
            while (left-- > 0)
            {
                await NextFrameAsync().ConfigureAwait(false);
                await threads.Enter(EngineThread.Game);
            }
        }
    }

    public void Pump()
    {
        TaskCompletionSource<bool>? nextFrame = _nextFrame;
        _nextFrame = null;
        nextFrame?.TrySetResult(true);
    }

    /// <summary>
    /// <c>wait</c>, which runs <see cref="WaitAsync"/>.
    /// </summary>
    internal Command Create()
    {
        Argument<string> until = new("until")
        {
            Description = "How many frames pass first, or seconds as 10s, or loaded, or drawn",
        };
        Command command = new(
            "wait",
            "Waits for a number of frames, seconds ending in s, a loaded world or the first drawn frame"
        )
        {
            until,
        };
        command.SetAction((parsed, cancel) => WaitAsync(parsed.GetRequiredValue(until)));

        return command;
    }

    private Task<bool> NextFrameAsync() =>
        (_nextFrame ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
}
