using System.Linq;
using Magic.Ecs;
using Magic.Gem;
using Magic.Resources.Components;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Ecs;

/// <summary>
/// The component types that Core and the gems declare, found by id and by type.
/// </summary>
public sealed class ComponentTypesTests
{
    private const ulong TransformId = 7;

    [Fact]
    public void FindByIdGivesAComponentOfCore()
    {
        ComponentTypes types = CreateTypes();

        Result<ComponentType> found = types.Find(TransformId);

        Assert.Equal(typeof(Transform), found.Value?.Type);
    }

    [Fact]
    public void FindByIdFailsForAnIdThatNothingDeclares()
    {
        ComponentTypes types = CreateTypes();

        Result<ComponentType> found = types.Find(TransformId + 1);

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
            types.Find(TransformId).Value ?? throw new InvalidOperationException("Core declares the transform.");

        Type visited = type.Visit(new TypeOf());

        Assert.Equal(typeof(Transform), visited);
    }

    // The table with one component of Core, with an id as a run gives it from the component's asset.
    private static ComponentTypes CreateTypes()
    {
        ComponentTypes types = new();
        _ = types.Register(
            GemRegistration
                .Create(App.CoreName, static gem => gem.Component(JsonTypes.Default.Transform))
                .ComponentTypes.Select(static type => (type, (ulong?)TransformId))
        );

        return types;
    }

    private sealed class TypeOf : IComponentVisitor<Type>
    {
        public Type Visit<T>()
            where T : unmanaged, IComponent => typeof(T);
    }
}
