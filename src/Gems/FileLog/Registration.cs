using Magic.Debugging;
using Magic.Files;
using Magic.Gem;

namespace Magic.FileLog;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services =>
                LogFile.Open(services.Get<IFileSystem>(), services.Get<Folders>(), services.Get<Log>())
            )
            .Command(static services => services.Get<LogFile>().CreateCommand(services.Get<Log>()));
}
