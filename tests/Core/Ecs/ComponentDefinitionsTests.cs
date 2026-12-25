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
        ComponentDefinitions definitions = new();

        Result<ComponentDefinition> found = definitions.Find(nameof(Transform));

        Assert.Equal(typeof(Transform), found.Value?.Type);
    }

    [Fact]
    public void FindByNameFailsForANameThatNothingDeclares()
    {
        ComponentDefinitions definitions = new();

        Result<ComponentDefinition> found = definitions.Find("NoSuchComponent");

        Assert.False(found.Ok);
    }

    [Fact]
    public void FindByTypeGivesTheDefinitionOfTheComponent()
    {
        ComponentDefinitions definitions = new();

        ComponentDefinition? found = definitions.Find(typeof(Transform));

        Assert.Equal(nameof(Transform), found?.Name);
    }

    [Fact]
    public void FindByTypeGivesNullForATypeThatNothingDeclares()
    {
        ComponentDefinitions definitions = new();

        ComponentDefinition? found = definitions.Find(typeof(ComponentDefinitionsTests));

        Assert.Null(found);
    }

    [Fact]
    public void VisitCallsTheVisitorWithTheTypeOfTheComponent()
    {
        ComponentDefinitions definitions = new();
        ComponentDefinition definition =
            definitions.Find(nameof(Transform)).Value
            ?? throw new InvalidOperationException("Core declares the transform.");

        Type visited = definition.Visit(new TypeOf());

        Assert.Equal(typeof(Transform), visited);
    }

    private sealed class TypeOf : IComponentVisitor<Type>
    {
        public Type Visit<T>()
            where T : unmanaged, IComponent => typeof(T);
    }
}
