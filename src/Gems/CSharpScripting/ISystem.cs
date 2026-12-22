using Magic.Ecs;
using Magic.Projects;
using Magic.Scripting;
using Magic.Worlds;

namespace Magic.CSharpScripting;

/// <summary>
/// A system over the entities that have a <typeparamref name="T1"/>, which it can change.
/// </summary>
public interface ISystem<T1> : ISystem
    where T1 : unmanaged, IComponent
{
    /// <summary>
    /// Does one frame of the system's work over <paramref name="entities"/>.
    /// </summary>
    void Run(in Frame frame, EcsQuery<EcsMutableChunk<T1>> entities);

    void ISystem.Run(in Frame frame, World world) => Run(frame, world.Mutate<T1>());
}

/// <summary>
/// A system over the entities that have both a <typeparamref name="T1"/> and a <typeparamref name="T2"/>, which it can
/// change.
/// </summary>
public interface ISystem<T1, T2> : ISystem
    where T1 : unmanaged, IComponent
    where T2 : unmanaged, IComponent
{
    /// <summary>
    /// Does one frame of the system's work over <paramref name="entities"/>.
    /// </summary>
    void Run(in Frame frame, EcsQuery<EcsMutableChunk<T1, T2>> entities);

    void ISystem.Run(in Frame frame, World world) => Run(frame, world.Mutate<T1, T2>());
}
