using Magic.Media;
using Magic.Projects;
using Magic.Scripting;
using Magic.Worlds;

namespace Magic.ScriptStreamer;

/// <summary>
/// The gem that runs scripts: it starts a copy of each script that an entity has, calls its hooks each frame, keeps
/// its values in saves, and stops it when it ends.
/// </summary>
/// <remarks>
/// A gem of a script language makes the copies, and needs this gem, so it loads with that gem. A project that wants
/// scripts to run another way lists its own gem in place of this one.
/// </remarks>
public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<World>(),
                services.Get<Assets>(),
                services.Get<Scripts>(),
                services
            ))
            .HookIntoWorldSave(static made => made.Streamer);
}
