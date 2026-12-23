using System.Linq;
using System.Text.Json.Serialization;
using Magic.Ecs;
using Magic.Projects;
using Magic.Scripting;
using Xunit;

namespace Magic.Tests.Projects;

/// <summary>
/// What a gem's registration describes, before a run makes it.
/// </summary>
public sealed partial class GemDescriptionTests
{
    [Fact]
    public void ProvidesKeepsThePartsInTheOrderOfTheCalls()
    {
        GemDescription gem = GemDescription.Describe(
            "Parts",
            gem => gem.Provides(_ => new Wheel()).Provides(_ => new Axle())
        );

        IEnumerable<Type> types = gem.Parts.Select(part => part.Type);

        Assert.Equal([typeof(Wheel), typeof(Axle)], types);
    }

    [Fact]
    public void ProvidesNamesThePartByTheTypeThatTheGemGives()
    {
        GemDescription gem = GemDescription.Describe("Parts", gem => gem.Provides<IRound>(_ => new Wheel()));

        ProvidedPart part = Assert.Single(gem.Parts);

        Assert.Equal(typeof(IRound), part.Type);
    }

    [Fact]
    public void AHookThatDoesNotReadTheFrameRunsWithTheFrame()
    {
        int runs = 0;
        GemDescription gem = GemDescription.Describe("Hooks", gem => gem.Update(_ => () => runs++));
        FrameHook hook = gem.Hooks.Single().Make(new Services());

        hook(
            new Frame
            {
                Index = 0,
                AppSec = 0,
                AppDeltaSec = 0,
                SimSec = 0,
                SimDeltaSec = 0,
            }
        );

        Assert.Equal(1, runs);
    }

    [Fact]
    public void ScriptNamesTheClassByItsType()
    {
        GemDescription gem = GemDescription.Describe("Scripts", gem => gem.Script<Spinner>());

        ScriptClass script = Assert.Single(gem.Scripts);

        Assert.Equal(nameof(Spinner), script.Name);
    }

    [Fact]
    public void ScriptMakesANewScriptForEachCall()
    {
        GemDescription gem = GemDescription.Describe("Scripts", gem => gem.Script<Spinner>());
        ScriptClass script = gem.Scripts.Single();

        IScript first = script.Make();
        IScript second = script.Make();

        Assert.NotSame(first, second);
    }

    [Fact]
    public void ComponentAddsTheJsonContextOfItsContract()
    {
        GemDescription gem = GemDescription.Describe(
            "Components",
            gem => gem.Component(GemDescriptionTestsJson.Default.GemDescriptionTestsSpin)
        );

        JsonSerializerContext context = Assert.Single(gem.Contexts);

        Assert.Same(GemDescriptionTestsJson.Default, context);
    }

    private interface IRound;

    private sealed class Wheel : IRound;

    private sealed class Axle;

    /// <summary>
    /// A script that does nothing.
    /// </summary>
    private sealed class Spinner : IScript;

    [JsonSerializable(typeof(GemDescriptionTestsSpin))]
    private sealed partial class GemDescriptionTestsJson : JsonSerializerContext;
}

/// <summary>
/// A component for <see cref="GemDescriptionTests"/>.
/// </summary>
internal struct GemDescriptionTestsSpin : IComponent
{
    public int Value;
}
