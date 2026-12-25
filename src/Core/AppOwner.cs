using System.IO;

namespace Magic;

/// <summary>
/// The app that started Magic and holds its standard input and output, for example an editor, with what the gem that
/// speaks to it learned from it.
/// </summary>
/// <remarks>
/// <para>
/// The terminal then neither reads the input as commands nor writes results to the output, so a gem such as Bridge can
/// speak to the owner on them.
/// </para>
/// <para>
/// The owner greets Magic one time, but the gem that speaks to it is made again with each run. So what the greeting
/// gave is here, where a restart keeps it. Any thread.
/// </para>
/// </remarks>
public sealed class AppOwner(string name)
{
    private volatile bool _isReady;
    private volatile bool _isStopping;
    private volatile string? _framePipe;
    private volatile Stream? _frames;
    private volatile Task _frameSent = Task.CompletedTask;

    /// <summary>
    /// The name of the owner, which the log shows.
    /// </summary>
    public string Name { get; } = name;

    /// <summary>
    /// Whether the owner has read Magic's answer to its greeting.
    /// </summary>
    /// <remarks>
    /// From then on, it takes the log and the frames.
    /// </remarks>
    public bool IsReady
    {
        get => _isReady;
        set => _isReady = value;
    }

    /// <summary>
    /// Whether the owner asked Magic to shut down.
    /// </summary>
    /// <remarks>
    /// From then on, it takes no more messages.
    /// </remarks>
    public bool IsStopping
    {
        get => _isStopping;
        set => _isStopping = value;
    }

    /// <summary>
    /// The name of the pipe that the owner reads frames from; null when it asked for none.
    /// </summary>
    public string? FramePipe
    {
        get => _framePipe;
        set => _framePipe = value;
    }

    /// <summary>
    /// The connection to <see cref="FramePipe"/> once it is made; else null.
    /// </summary>
    /// <remarks>
    /// The owner takes one connection, so the frames of each run go on the same one.
    /// </remarks>
    public Stream? Frames
    {
        get => _frames;
        set => _frames = value;
    }

    /// <summary>
    /// The send of the newest frame on <see cref="Frames"/>, which the next frame waits for.
    /// </summary>
    /// <remarks>
    /// A send that started goes on when its run ends, so that the connection never holds a part of a frame.
    /// </remarks>
    public Task FrameSent
    {
        get => _frameSent;
        set => _frameSent = value;
    }
}
