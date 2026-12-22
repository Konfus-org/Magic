namespace Magic.Projects;

/// <summary>
/// The object of a gem, which its <see cref="GemBuilder.EntryPoint{T}"/> makes, when its hooks run each frame.
/// </summary>
/// <remarks>
/// <para>
/// Magic makes the gems in the order that the project lists them. A gem that takes a part of another gem is made after
/// that gem. Magic disposes the gems in reverse order.
/// </para>
/// <para>
/// The hooks run each frame on the game thread, in this order over the gems. Implement the hooks the gem needs, and
/// let each call the parts.
/// </para>
/// </remarks>
public interface IGem
{
    /// <summary>
    /// Does the game's work, one time a frame.
    /// </summary>
    void Update(in Frame frame) { }

    /// <summary>
    /// Does deterministic work that does not depend on the frame rate, such as physics.
    /// </summary>
    /// <remarks>
    /// It runs after <see cref="Update"/>, as many times a frame as the clock owes, up to its limit. Each run gets one
    /// step's clocks and no messages.
    /// </remarks>
    void FixedUpdate(in Frame frame) { }

    /// <summary>
    /// Does what follows from the frame's work: transforms, listeners, and what goes back to where it came from.
    /// </summary>
    void LateUpdate(in Frame frame) { }
}
