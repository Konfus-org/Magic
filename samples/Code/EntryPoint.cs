using Magic.Projects;

namespace Magic.Samples.Code;

/// <summary>
/// The samples' gem, which their code is: it brings the day that the console holds, which the scripts take.
/// </summary>
public sealed class EntryPoint(Day day) : IGem
{
    /// <summary>
    /// The hour that the console holds each day cycle at. Game thread.
    /// </summary>
    public Day Day { get; } = day;
}
