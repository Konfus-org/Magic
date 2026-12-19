using System.Diagnostics;
using System.Globalization;
using Magic.Debugging;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>wait</c>: holds the lines after it for a number of frames, or of seconds that end in <c>s</c>.
/// </summary>
/// <remarks>
/// With <c>loaded</c>, it holds until the world has content and does not load. With <c>drawn</c>, it holds until the
/// first frame is drawn.
/// </remarks>
internal sealed class WaitCommand(CommandQueue queue, World world)
{
    [ConsoleCommand(
        "wait",
        "Holds the lines after it for a number of frames, or of seconds ending in s, or until the world has loaded or the first frame is drawn"
    )]
    public void Wait([Argument("How many frames pass first, or seconds as 10s, or loaded, or drawn")] string until)
    {
        if (until == "loaded")
        {
            queue.Hold(() => queue.IsChangingWorld || world.IsLoading || world.Domains.IsEmpty);

            return;
        }

        if (until == "drawn")
        {
            queue.Hold(() => !queue.HasDrawn);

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
            queue.Hold(() => Stopwatch.GetTimestamp() < end);
        }
        else
        {
            // Each TryDequeue counts as one frame.
            int left = (int)count;
            queue.Hold(() => left-- > 0);
        }
    }
}
