using Magic.Debugging;
using Magic.Gem;
using Magic.Platform;
using Magic.Worlds;

namespace Magic.WorldStreaming;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.StreamingSettings, "World.Streaming")
            .Provides(static services => new DomainStreamer(
                services.Get<World>(),
                services.Get<StreamingSettings>(),
                services.Find<IWindow>(),
                services.Get<Log>()
            ))
            .Update(static services => services.Get<DomainStreamer>().Update);
}
