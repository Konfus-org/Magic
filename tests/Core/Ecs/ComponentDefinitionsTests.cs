using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Ecs;

/// <summary>
/// The components that Core and the gems declare, found by name and by type.
/// </summary>
public sealed class ComponentDefinitionsTests
{
    [Fact]
    public void FindByNameGivesAComponentOfCore()
    {
        Result<ComponentDefinition> found = ComponentDefinitions.Find(nameof(Transform));

        Assert.Equal(typeof(Transform), found.Value?.Type);
    }

    [Fact]
    public void FindByNameFailsForANameThatNothingDeclares()
    {
        Result<ComponentDefinition> found = ComponentDefinitions.Find("NoSuchComponent");

        Assert.False(found.Ok);
    }

    [Fact]
    public void FindByTypeGivesTheDefinitionOfTheComponent()
    {
        ComponentDefinition? found = ComponentDefinitions.Find(typeof(Transform));

        Assert.Equal(nameof(Transform), found?.Name);
    }

    [Fact]
    public void FindByTypeGivesNullForATypeThatNothingDeclares()
    {
        ComponentDefinition? found = ComponentDefinitions.Find(typeof(ComponentDefinitionsTests));

        Assert.Null(found);
    }

    [Fact]
    public void VisitCallsTheVisitorWithTheTypeOfTheComponent()
    {
        ComponentDefinition definition =
            ComponentDefinitions.Find(nameof(Transform)).Value
            ?? throw new InvalidOperationException("Core declares the transform.");

        Type visited = definition.Visit(new TypeOf());

        Assert.Equal(typeof(Transform), visited);
    }

    /// <summary>
    /// Gives the type argument that it is called with.
    /// </summary>
    private sealed class TypeOf : IComponentVisitor<Type>
    {
        public Type Visit<T>()
            where T : unmanaged, IComponent => typeof(T);
    }
}
