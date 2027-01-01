namespace Magic.Worlds;

/// <summary>
/// Decides which domains with bounds of the open realm are loaded. A gem provides it. With none, the world loads each
/// of them when the realm opens.
/// </summary>
/// <remarks>
/// It reads <see cref="World.Realm"/> and <see cref="World.Domains"/>, and calls <see cref="World.LoadAsync"/> and
/// <see cref="World.Unload"/>. A domain without bounds is not its choice: the world loads it with the realm.
/// </remarks>
public interface IWorldStreaming
{
    /// <summary>
    /// The world calls it one time in each frame, before the hooks of the gems, also while no realm is open. Game
    /// thread.
    /// </summary>
    void Update(World world, in Frame frame);
}
