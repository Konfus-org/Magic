using System.Threading.Channels;
using Magic.Utils;

namespace Magic.CommandLine;

/// <summary>
/// The terminal that Magic runs in, which outlasts the runs and the gems: the lines that come in, the results of the
/// commands, and the progress of a command. Any thread.
/// </summary>
/// <remarks>
/// The host owns it, because one thread reads the input for the whole process. A gem that read it on a thread of its
/// own would keep its code from unloading, and the next run would read beside it.
/// </remarks>
public interface ITerminal
{
    /// <summary>
    /// The lines that a person typed or that were piped in. It completes when the input ends. When an owner holds the
    /// input (<see cref="App.Owner"/>), they are the owner's messages.
    /// </summary>
    ChannelReader<string> Lines { get; }

    /// <summary>
    /// Draws a command's progress, each report over the last.
    /// </summary>
    IProgress<LoadProgress> Progress { get; }

    /// <summary>
    /// Writes <paramref name="line"/>, a command's result: to the standard output, or to the standard error when an
    /// owner holds the output.
    /// </summary>
    void WriteResult(string line);
}
