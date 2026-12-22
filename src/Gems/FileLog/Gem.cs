using Magic.Files;
using Magic.Projects;

namespace Magic.FileLog;

/// <summary>
/// The gem that writes the log of the process to a file, and gives the crash file its folder.
/// </summary>
public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => LogFile.Open(services.Get<IFileSystem>())).LogSink(static made => made);
}
