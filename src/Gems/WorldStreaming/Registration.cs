using Magic.Debugging;
using Magic.Gem;
using Magic.Platform;
using Magic.Worlds;

namespace Magic.WorldStreaming;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.StreamingSettings, "World.Streaming")
            .Provides<IWorldStreaming>(static services => new DomainStreamer(
                services.Get<StreamingSettings>(),
                services.Find<IWindow>(),
                services.Get<Log>()
            ));
}
