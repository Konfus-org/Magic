using Magic.Debugging;
using Magic.Gem;
using Magic.Worlds;

namespace Magic.WorldStreaming;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Component(JsonTypes.Default.Chunk)
            .Provides(static services => new ChunkLoader(services.Get<World>(), services.Get<Log>()))
            .Update(static services => services.Get<ChunkLoader>().Update);
}
