namespace Magic.Ecs;

/// <summary>
/// A component type that Core or a gem declares: its name in files, and typed work over it.
/// </summary>
/// <remarks>
/// Code that holds a component only as <see cref="IComponent"/>, such as the ECS when a file adds it, does its typed
/// work through <see cref="Visit"/>. A published game cannot make a generic type at run time, so the type argument
/// comes from the declaration.
/// </remarks>
public abstract class ComponentType
{
    private protected ComponentType(Type type) => Type = type;

    /// <summary>
    /// The name of its struct, which a person reads and types. A file names the component by the id of its asset.
    /// </summary>
    public string Name => Type.Name;

    public Type Type { get; }

    /// <summary>
    /// Calls <see cref="IComponentVisitor{TResult}.Visit{T}"/> with this component's struct as the type argument.
    /// </summary>
    public abstract TResult Visit<TResult>(IComponentVisitor<TResult> visitor);

    internal static ComponentType Create<T>()
        where T : unmanaged, IComponent => new Typed<T>();

    private sealed class Typed<T>() : ComponentType(typeof(T))
        where T : unmanaged, IComponent
    {
        public override TResult Visit<TResult>(IComponentVisitor<TResult> visitor) => visitor.Visit<T>();
    }
}

/// <summary>
/// Typed work over a component that is known only by its <see cref="ComponentType"/>.
/// </summary>
/// <remarks>
/// A visitor: <see cref="ComponentType.Visit"/> calls back with the type argument.
/// </remarks>
public interface IComponentVisitor<out TResult>
{
    TResult Visit<T>()
        where T : unmanaged, IComponent;
}
