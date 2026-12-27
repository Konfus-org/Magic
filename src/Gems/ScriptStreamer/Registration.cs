using Magic.Debugging;
using Magic.Files;
using Magic.Gem;
using Magic.Media;
using Magic.Worlds;

namespace Magic.ScriptStreamer;

public static class Registration
{
    // A gem of a script language reads the scripts, and needs this gem, so it loads with that gem. A project that wants
    // scripts to run another way lists its own gem in place of this one.
    public static void Register(GemDescription gem) =>
        gem.Settings(JsonTypes.Default.PacingSettings, "Scripts.Pacing")
            .Provides(static services => new Streamer(
                services.Get<World>(),
                services.Get<Assets>(),
                services,
                services.Get<JsonDialect>(),
                services.Get<PacingSettings>(),
                services.Get<Log>()
            ))
            .Update(static services => services.Get<Streamer>().Update)
            .FixedUpdate(static services => services.Get<Streamer>().FixedUpdate)
            .LateUpdate(static services => services.Get<Streamer>().LateUpdate);
}
