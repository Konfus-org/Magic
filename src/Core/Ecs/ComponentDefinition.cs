using System.Text.Json.Serialization.Metadata;

namespace Magic.Ecs;

/// <summary>
/// A component type that Core or a gem declares: its name in files, and typed work over it.
/// </summary>
/// <remarks>
/// Code that holds a component only as <see cref="IComponent"/>, such as the ECS when a file adds it, does its typed
/// work through <see cref="Visit"/>. A published game cannot make a generic type at run time, so the type argument
/// comes from the declaration.
/// </remarks>
public abstract class ComponentDefinition
{
    private protected ComponentDefinition(Type type, JsonTypeInfo contract)
    {
        Type = type;
        Contract = contract;
    }

    /// <summary>
    /// The name that files give the component: the name of its struct.
    /// </summary>
    public string Name => Type.Name;

    public Type Type { get; }

    /// <summary>
    /// The JSON contract of the struct, from the JSON context of its assembly.
    /// </summary>
    public JsonTypeInfo Contract { get; }

    /// <summary>
    /// Calls <see cref="IComponentVisitor{TResult}.Visit{T}"/> with this component's struct as the type argument.
    /// </summary>
    public abstract TResult Visit<TResult>(IComponentVisitor<TResult> visitor);

    internal static ComponentDefinition Create<T>(JsonTypeInfo<T> contract)
        where T : unmanaged, IComponent => new Typed<T>(contract);

    private sealed class Typed<T>(JsonTypeInfo<T> contract) : ComponentDefinition(typeof(T), contract)
        where T : unmanaged, IComponent
    {
        public override TResult Visit<TResult>(IComponentVisitor<TResult> visitor) => visitor.Visit<T>();
    }
}

/// <summary>
/// Typed work over a component that is known only by its <see cref="ComponentDefinition"/>.
/// </summary>
/// <remarks>
/// A visitor: <see cref="ComponentDefinition.Visit"/> calls back with the type argument.
/// </remarks>
public interface IComponentVisitor<out TResult>
{
    TResult Visit<T>()
        where T : unmanaged, IComponent;
}
