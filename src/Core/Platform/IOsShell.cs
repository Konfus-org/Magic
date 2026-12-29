namespace Magic.Platform;

/// <summary>
/// What the OS shows the user outside the window, such as its file manager.
/// </summary>
/// <remarks>
/// A platform gem provides it. A run with no such gem has none.
/// </remarks>
public interface IOsShell
{
    /// <summary>
    /// Shows <paramref name="file"/> in the OS's file manager, selected where the OS can do that.
    /// </summary>
    /// <remarks>
    /// Call it from any thread. A file manager that does not start is a warning in the log.
    /// </remarks>
    void RevealFile(string file);
}
