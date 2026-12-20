namespace Magic.CommandLine;

/// <summary>
/// A command target with work that must advance once per game frame.
/// </summary>
/// <remarks>
/// The CLI calls <see cref="Pump"/> on the game thread while the run is active.
/// </remarks>
public interface ICommandPump
{
    /// <summary>
    /// Advances this command's ongoing work by one game frame.
    /// </summary>
    void Pump();
}
