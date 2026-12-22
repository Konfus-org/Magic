namespace Magic.CommandLine.Services;

/// <summary>
/// A command of the host with work that must advance once per game frame, such as <c>wait</c>.
/// </summary>
/// <remarks>
/// The CLI calls <see cref="Pump"/> on the game thread while the run is active.
/// </remarks>
internal interface ICommandPump
{
    /// <summary>
    /// Advances this command's ongoing work by one game frame.
    /// </summary>
    void Pump();
}
