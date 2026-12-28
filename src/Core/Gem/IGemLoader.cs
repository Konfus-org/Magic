using Magic.Debugging;
using Magic.Projects;

namespace Magic.Gem;

/// <summary>
/// Where the code of the gems comes from. A development build loads each gem from its assembly, and loads it again
/// for the next run.
/// </summary>
internal interface IGemLoader
{
    /// <summary>
    /// The gems that <paramref name="project"/> lists and its own code, loaded, in the order that a run makes them.
    /// </summary>
    LoadedGems Load(Project project, Log log);
}
