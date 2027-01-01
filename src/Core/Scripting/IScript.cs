using Magic.Ecs;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Worlds;

namespace Magic.Scripting;

/// <summary>
/// What an entity does: a copy of a <see cref="Script"/> asset, in any language, that a gem makes and another gem runs.
/// </summary>
/// <remarks>
/// <para>
/// An entity has a script when its <see cref="ScriptContainer"/> component holds the handle of the script. Each entity
/// gets its own copy. The gem of the script's language makes the copy (<see cref="Script.Create"/>). The gem
/// that runs scripts sets the values of the slot on it, calls <see cref="Start"/>, then the hooks of
/// <see cref="IBehavior"/> or <see cref="ISystem"/>, and <see cref="Stop"/> when the copy ends.
/// </para>
/// <para>
/// A copy takes the parts and the settings that it needs in its constructor, which the declaration of the script calls
/// (<see cref="Gem.GemRegistration.Script{T}(Func{Gem.Services, T})"/>). JSON reads and sets the members of a copy, and
/// never makes one.
/// </para>
/// </remarks>
public interface IScript
{
    /// <summary>
    /// Starts the copy on its entity, in the first frame that it runs, after the values of its slot are set.
    /// </summary>
    /// <param name="owner">The entity that has the script.</param>
    /// <param name="world">The world of the entity.</param>
    /// <remarks>
    /// Call it on the game thread. A copy from a save starts too, with the values that the save kept. A script whose
    /// first work must not run again then checks those values.
    /// </remarks>
    void Start(Entity owner, World world) { }

    /// <summary>
    /// Ends the copy: its slot went, its entity was destroyed, it threw, or the world or the run ended.
    /// </summary>
    /// <remarks>
    /// Undo here what <see cref="Start"/> made, and free what the copy holds. It also follows a <see cref="Start"/> that
    /// threw, so what is undone here can be made in part. Call it on the game thread.
    /// </remarks>
    void Stop() { }
}
