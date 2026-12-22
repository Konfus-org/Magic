using System.Collections.Immutable;
using Magic.Graphics;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Projects;
using Magic.Threading;
using Xunit;

namespace Magic.Tests.Graphics;

/// <summary>
/// The gems' parts that render: how they are ordered, refused and run by the render scheduler.
/// </summary>
/// <remarks>
/// Parts are ordered as they register, from what each takes and makes. They are refused when two make one type or they
/// form a cycle. Each takes what the parts before it made this frame.
/// </remarks>
public sealed class RenderingTests
{
    private const string Gem = "Magic.Core.Tests";

    private static readonly Frame _frame = new()
    {
        Index = 0,
        AppSec = 0,
        AppDeltaSec = 0,
        SimSec = 0,
        SimDeltaSec = 0,
    };

    [Fact]
    public void RegisterPutsEachMakerBeforeItsTakers()
    {
        List<string> calls = [];
        Pump(new Shade(calls), new Trace(calls), new World(calls, new View(1)));

        Assert.Equal(["World", "Trace", "Shade"], calls);
    }

    [Fact]
    public void RegisterLeavesAGemThatDoesNotRenderOut()
    {
        List<string> calls = [];
        Pump(new Plain(), new World(calls, new View(1)));

        Assert.Equal(["World"], calls);
    }

    [Fact]
    public void PumpSkipsAGemWhoseRequiredInputNoGemMakes()
    {
        List<string> calls = [];
        Pump(new Lost(calls), new World(calls, new View(1)));

        Assert.Equal(["World"], calls);
    }

    [Fact]
    public void RegisterThrowsWhenTwoGemsMakeOneType()
    {
        using Rendering rendering = new(new Threads());
        RenderSteps steps = new(rendering.State);
        steps.Register(Steps(new World([], new View(1))));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            steps.Register(Steps(new World([], new View(2))))
        );

        Assert.Contains(nameof(View), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RegisterThrowsWhenInputsFormACycle()
    {
        using Rendering rendering = new(new Threads());
        RenderSteps steps = new(rendering.State);
        steps.Register(Steps(new Egg()));

        Assert.Throws<InvalidOperationException>(() => steps.Register(Steps(new Hen())));
    }

    [Fact]
    public void PumpHandsEachOutputToItsTakers()
    {
        Shade shade = new([]);
        Pump(new World([], new View(7)), new Trace([]), shade);

        Assert.Equal(new ShadeInput(new View(7), new Light(8)), shade.Taken);
    }

    [Fact]
    public void PumpGivesNullForANullableInputNoListedGemMakes()
    {
        Shade shade = new([]);
        Pump(new World([], new View(7)), shade);

        Assert.Equal(new ShadeInput(new View(7), null), shade.Taken);
    }

    [Fact]
    public void PumpSkipsAGemWhoseRequiredInputWasNotMadeThisFrame()
    {
        Shade shade = new([]);
        Pump(new World([], null), new Trace([]), shade);

        Assert.Null(shade.Taken);
    }

    [Fact]
    public void PumpCallsAGemThatTakesAndMakesNothingAfterTheOthers()
    {
        List<string> calls = [];
        Pump(new Overlay(calls), new World(calls, new View(1)));

        Assert.Equal(["World", "Overlay"], calls);
    }

    private static void Pump(params object[] parts)
    {
        using Rendering rendering = new(new Threads());
        RenderSteps steps = new(rendering.State);
        foreach (object part in parts)
        {
            steps.Register(Steps(part));
        }

        steps.Run(_frame, rendering.Graph, null);
        rendering.Graph.Finish();
    }

    // The steps of a part, as its gem registers them.
    private static ImmutableArray<RenderStep> Steps(object part) =>
        part switch
        {
            World world => [RenderStep.Into(world, Gem)],
            Trace trace => [RenderStep.Of(trace, Gem, static inputs => new TraceInput(inputs.Get<View>()))],
            Shade shade =>
            [
                RenderStep.From(shade, Gem, static inputs => new ShadeInput(inputs.Get<View>(), inputs.Find<Light>())),
            ],
            Lost lost => [RenderStep.From(lost, Gem, static inputs => new EggInput(inputs.Get<Light>()))],
            Overlay overlay => [RenderStep.Of(overlay, Gem)],
            Egg egg => [RenderStep.Of(egg, Gem, static inputs => new EggInput(inputs.Get<Light>()))],
            Hen hen => [RenderStep.Of(hen, Gem, static inputs => new HenInput(inputs.Get<View>()))],
            _ => [],
        };

    private readonly record struct View(int Id);

    private readonly record struct Light(int Id);

    private readonly record struct TraceInput(View View);

    private readonly record struct ShadeInput(View View, Light? Light);

    private readonly record struct EggInput(Light Light);

    private readonly record struct HenInput(View View);

    private sealed class Plain;

    private sealed class World(List<string> calls, View? made) : IRenderInto<View>
    {
        public View? Render(in RenderFrame frame, RenderGraph graph)
        {
            calls.Add(nameof(World));

            return made;
        }
    }

    private sealed class Trace(List<string> calls) : IRender<TraceInput, Light>
    {
        public Light? Render(in RenderFrame frame, RenderGraph graph, in TraceInput input)
        {
            calls.Add(nameof(Trace));

            return new Light(input.View.Id + 1);
        }
    }

    private sealed class Shade(List<string> calls) : IRenderFrom<ShadeInput>
    {
        public ShadeInput? Taken { get; private set; }

        public void Render(in RenderFrame frame, RenderGraph graph, in ShadeInput input)
        {
            calls.Add(nameof(Shade));
            Taken = input;
        }
    }

    private sealed class Lost(List<string> calls) : IRenderFrom<EggInput>
    {
        public void Render(in RenderFrame frame, RenderGraph graph, in EggInput input) => calls.Add(nameof(Lost));
    }

    private sealed class Overlay(List<string> calls) : IRender
    {
        public void Render(in RenderFrame frame, RenderGraph graph) => calls.Add(nameof(Overlay));
    }

    private sealed class Egg : IRender<EggInput, View>
    {
        public View? Render(in RenderFrame frame, RenderGraph graph, in EggInput input) => new View(input.Light.Id);
    }

    private sealed class Hen : IRender<HenInput, Light>
    {
        public Light? Render(in RenderFrame frame, RenderGraph graph, in HenInput input) => new Light(input.View.Id);
    }
}
