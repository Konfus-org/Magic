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
        ComponentTypes types = new(GemRegistration.Create(Registration.CoreName, Registration.Register).ComponentTypes);

        Result<ComponentType> found = types.Find(nameof(Transform));

        Assert.Equal(typeof(Transform), found.Value?.Type);
    }

    [Fact]
    public void FindByNameFailsForANameThatNothingDeclares()
    {
        ComponentTypes types = new(GemRegistration.Create(Registration.CoreName, Registration.Register).ComponentTypes);

        Result<ComponentType> found = types.Find("NoSuchComponent");

        Assert.False(found.Ok);
    }

    [Fact]
    public void FindByTypeGivesTheComponentTypeOfTheStruct()
    {
        ComponentTypes types = new(GemRegistration.Create(Registration.CoreName, Registration.Register).ComponentTypes);

        Result<ComponentType> found = types.Find(typeof(Transform));

        Assert.Equal(nameof(Transform), found.Value?.Name);
    }

    [Fact]
    public void FindByTypeFailsForATypeThatNothingDeclares()
    {
        ComponentTypes types = new(GemRegistration.Create(Registration.CoreName, Registration.Register).ComponentTypes);

        Result<ComponentType> found = types.Find(typeof(ComponentTypesTests));

        Assert.False(found.Ok);
    }

    [Fact]
    public void VisitCallsTheVisitorWithTheTypeOfTheComponent()
    {
        ComponentTypes types = new(GemRegistration.Create(Registration.CoreName, Registration.Register).ComponentTypes);
        ComponentType type =
            types.Find(nameof(Transform)).Value ?? throw new InvalidOperationException("Core declares the transform.");

        Type visited = type.Visit(new TypeOf());

        Assert.Equal(typeof(Transform), visited);
    }

    private sealed class TypeOf : IComponentVisitor<Type>
    {
        public Type Visit<T>()
            where T : unmanaged, IComponent => typeof(T);
    }
}
