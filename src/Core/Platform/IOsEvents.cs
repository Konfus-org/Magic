namespace Magic.Platform;

/// <summary>
/// Takes the events of the OS, such as those of the window and of the input devices.
/// </summary>
/// <remarks>
/// The platform thread pumps the events again and again for the whole run, apart from the frames. Thus the window
/// answers the OS whatever the game does. The gem gives the result to the game thread as data. With no gem that
/// provides it, the platform thread only waits.
/// </remarks>
public interface IOsEvents
{
    /// <summary>
    /// Takes the OS events since the last pump, and waits a short time for one if there are none.
    /// </summary>
    /// <remarks>
    /// Call it only on the platform thread.
    /// </remarks>
    void Pump();
}

// For a run with no gem that takes the events of the OS: each pump only waits, so that the platform thread does
// not spin.
internal sealed class NoOsEvents(App app) : IOsEvents
{
    private static readonly TimeSpan _wait = TimeSpan.FromMilliseconds(10);

    public void Pump() => app.Lifetime.WaitHandle.WaitOne(_wait);
}
