namespace Magic.Platform;

/// <summary>
/// Takes the OS events for a platform gem, and shows a file in the OS's file manager.
/// </summary>
/// <remarks>
/// The platform thread pumps the events again and again for the whole run, apart from the frames. Thus the window
/// answers the OS whatever the game does. The gem gives the result to the game thread as data.
/// </remarks>
public interface IPlatform
{
    /// <summary>
    /// Takes the OS events since the last pump, and waits a short time for one if there are none.
    /// </summary>
    /// <remarks>
    /// Call it only on the platform thread.
    /// </remarks>
    void Pump();

    /// <summary>
    /// Shows <paramref name="file"/> in the OS's file manager, selected where the OS can do that.
    /// </summary>
    /// <remarks>
    /// Call it from any thread. A file manager that does not start is a warning in the log.
    /// </remarks>
    void RevealFile(string file);
}
