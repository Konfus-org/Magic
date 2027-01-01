using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Media;
using Magic.Scripting;
using Magic.Worlds;

namespace Magic.CSharpScripting;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Settings(JsonTypes.Default.PacingSettings, "Scripts.Pacing")
            .Provides(static services => new Importer(services.Get<ScriptTypes>()))
            .Provides(static services => new Streamer(
                services.Get<World>(),
                services.Get<Assets>(),
                services.Get<JsonFormat>(),
                services.Get<PacingSettings>(),
                services.Get<Log>()
            ))
            .Update(static services => services.Get<Streamer>().Update)
            .FixedUpdate(static services => services.Get<Streamer>().FixedUpdate)
            .LateUpdate(static services => services.Get<Streamer>().LateUpdate);
}
