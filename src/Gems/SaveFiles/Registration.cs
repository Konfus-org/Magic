using Magic.Files;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.SaveFiles;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides<ISaveSerializer>(static _ => new SaveSerializer())
            .Provides(static services => new SaveCommands(
                services.Get<App>(),
                services.Get<World>(),
                services.Get<IFileSystem>(),
                services.Get<IProgress<LoadProgress>>()
            ))
            .Command(static services => services.Get<SaveCommands>().CreateSave())
            .Command(static services => services.Get<SaveCommands>().CreateLoad());
}
