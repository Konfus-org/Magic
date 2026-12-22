using Magic.Projects;
using Magic.Worlds;

namespace Magic.Scripting;

/// <summary>
/// A script that does work over many entities each frame.
/// </summary>
/// <remarks>
/// Give an entity of its own the system, as any script. The system runs while that entity has it. It runs in
/// <c>Update</c> on the game thread, each frame, wherever its entity is. If it throws, the error is logged and the
/// system ends.
/// </remarks>
public interface ISystem : IScript
{
    /// <summary>
    /// Does one frame of the system's work over the entities of <paramref name="world"/>.
    /// </summary>
    void Run(in Frame frame, World world);
}
