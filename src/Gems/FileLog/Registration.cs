using Magic.Files;
using Magic.Projects;

namespace Magic.FileLog;

/// <summary>
/// The gem that writes the log of the process to a file, and gives the crash file its folder.
/// </summary>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => LogFile.Open(services.Get<IFileSystem>()));
}
