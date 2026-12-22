using Magic.Files;
using Magic.Projects;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.SaveFiles;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<App>(),
                services.Get<World>(),
                services.Get<IFileSystem>(),
                services.Get<IProgress<LoadProgress>>()
            ))
            .Provides<ISaveSerializer>(static made => made.SaveSerializer)
            .Command(static made => made.CreateSave())
            .Command(static made => made.CreateLoad());
}
