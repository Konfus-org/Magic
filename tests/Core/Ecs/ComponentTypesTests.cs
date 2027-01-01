using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Gem;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Ecs;

/// <summary>
/// The component types that Core and the gems declare, found by name and by type.
/// </summary>
public sealed class ComponentTypesTests
{
    [Fact]
    public void FindByNameGivesAComponentOfCore()
    {
        ComponentTypes types = CreateTypes();

        Result<ComponentType> found = types.Find(nameof(Transform));

        Assert.Equal(typeof(Transform), found.Value?.Type);
    }

    [Fact]
    public void FindByNameFailsForANameThatNothingDeclares()
    {
        ComponentTypes types = CreateTypes();

        Result<ComponentType> found = types.Find("NoSuchComponent");

        Assert.False(found.Ok);
    }

    [Fact]
    public void FindByTypeGivesTheComponentTypeOfTheStruct()
    {
        ComponentTypes types = CreateTypes();

        Result<ComponentType> found = types.Find(typeof(Transform));

        Assert.Equal(nameof(Transform), found.Value?.Name);
    }

    [Fact]
    public void FindByTypeFailsForATypeThatNothingDeclares()
    {
        ComponentTypes types = CreateTypes();

        Result<ComponentType> found = types.Find(typeof(ComponentTypesTests));

        Assert.False(found.Ok);
    }

    [Fact]
    public void VisitCallsTheVisitorWithTheTypeOfTheComponent()
    {
        ComponentTypes types = CreateTypes();
        ComponentType type =
            types.Find(nameof(Transform)).Value ?? throw new InvalidOperationException("Core declares the transform.");

        Type visited = type.Visit(new TypeOf());

        Assert.Equal(typeof(Transform), visited);
    }

    // The table with one component of Core, as a run gives Core's own to it.
    private static ComponentTypes CreateTypes() =>
        new(
            GemRegistration
                .Create(App.CoreName, static gem => gem.Component(JsonTypes.Default.Transform))
                .ComponentTypes
        );

    private sealed class TypeOf : IComponentVisitor<Type>
    {
        public Type Visit<T>()
            where T : unmanaged, IComponent => typeof(T);
    }
}
