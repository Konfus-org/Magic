using Magic.Debugging;
using Magic.Files;
using Magic.Media;
using Magic.Projects;
using Magic.Worlds;

namespace Magic.ScriptStreamer;

/// <summary>
/// The gem that runs scripts: it starts a copy of each script that an entity has, calls its hooks each frame, keeps
/// its values in saves, and stops it when it ends.
/// </summary>
/// <remarks>
/// A gem of a script language reads the scripts, and needs this gem, so it loads with that gem. A project that wants
/// scripts to run another way lists its own gem in place of this one.
/// </remarks>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.PacingSettings, "Scripts.Pacing")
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
