using System.Threading.Channels;
using Magic.Utils;

namespace Magic.CommandLine;

/// <summary>
/// The terminal that Magic runs in, which outlasts the runs and the gems: the lines that come in, the results of the
/// commands, and the progress of a command.
/// </summary>
/// <remarks>
/// Use it from any thread. The host owns it, because one thread reads the input for the whole process. A gem that read
/// it on a thread of its own would keep its code from unloading, and the next run would read beside it.
/// </remarks>
public interface ITerminal
{
    /// <summary>
    /// The lines for the CLI: those that a person typed or that were piped in, and those that <see cref="Enter"/> gave.
    /// </summary>
    /// <remarks>
    /// When an owner holds the input (<see cref="App.Owner"/>), only <see cref="Enter"/> gives lines.
    /// </remarks>
    ChannelReader<string> Lines { get; }

    /// <summary>
    /// The lines of the input while an owner holds it, which are the owner's messages.
    /// </summary>
    /// <remarks>
    /// It completes when the input ends. With no owner, it stays empty.
    /// </remarks>
    ChannelReader<string> OwnerMessages { get; }

    /// <summary>
    /// Draws a command's progress, each report over the last.
    /// </summary>
    IProgress<LoadProgress> Progress { get; }

    /// <summary>
    /// Writes <paramref name="line"/>, a command's result: to the standard output, or to the standard error when an
    /// owner holds the output.
    /// </summary>
    void WriteResult(string line);

    /// <summary>
    /// Gives <paramref name="line"/> to <see cref="Lines"/>, as a typed line comes.
    /// </summary>
    void Enter(string line);
}
