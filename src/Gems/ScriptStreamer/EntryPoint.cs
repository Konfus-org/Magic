using Magic.Media;
using Magic.Projects;
using Magic.Scripting;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.ScriptStreamer;

/// <summary>
/// The gem's object: it runs the copies of the scripts that entities have, which the gems of their languages make.
/// </summary>
public sealed class EntryPoint : Disposable, IGem
{
    internal EntryPoint(World world, Assets assets, Scripts scripts, Services services)
    {
        Streamer = new Streamer(world, assets, scripts, services);
        Track(Streamer);
    }

    /// <summary>
    /// Runs the copies of the scripts and keeps their values across a save.
    /// </summary>
    internal Streamer Streamer { get; }

    public void Update(in Frame frame) => Streamer.Update(frame);

    public void FixedUpdate(in Frame frame) => Streamer.FixedUpdate(frame);

    public void LateUpdate(in Frame frame) => Streamer.LateUpdate(frame);
}
