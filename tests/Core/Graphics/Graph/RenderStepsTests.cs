using System.Collections.Immutable;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Testing;
using Magic.Worlds;
using Xunit;
using Log = Magic.Debugging.Log;
using Metrics = Magic.Debugging.Metrics;

namespace Magic.Tests.Graphics.Graph;

/// <summary>
/// The gems' parts that render: how they are ordered, refused and run by the render scheduler.
/// </summary>
/// <remarks>
/// Parts are ordered as they register, from what each takes and makes. They are refused when two make one type or they
/// form a cycle. Each takes what the parts before it made this frame.
/// </remarks>
public sealed class RenderStepsTests
{
    private const string Gem = "Core.Tests";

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
        using Metrics metrics = new();
        RenderSteps steps = new(new RenderState(new Log(new FakeTime())), metrics, new FakeTime());
        steps.Register(CreateSteps(new World([], new View(1))));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            steps.Register(CreateSteps(new World([], new View(2))))
        );

        Assert.Contains(nameof(View), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RegisterThrowsWhenInputsFormACycle()
    {
        using Metrics metrics = new();
        RenderSteps steps = new(new RenderState(new Log(new FakeTime())), metrics, new FakeTime());
        steps.Register(CreateSteps(new Egg()));

        Assert.Throws<InvalidOperationException>(() => steps.Register(CreateSteps(new Hen())));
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
        Log log = new(new FakeTime());
        RenderState state = new(log);
        RenderGraph graph = new(state, log);
        using Metrics metrics = new();
        RenderSteps steps = new(state, metrics, new FakeTime());
        Frame frame = new()
        {
            Index = 0,
            AppSec = 0,
            AppDeltaSec = 0,
            SimSec = 0,
            SimDeltaSec = 0,
        };
        foreach (object part in parts)
        {
            steps.Register(CreateSteps(part));
        }

        steps.Run(frame, graph, null);
        graph.Finish();
    }

    // The steps of a part, as its gem registers them.
    private static ImmutableArray<RenderStep> CreateSteps(object part) =>
        part switch
        {
            World world => [RenderStep.Create(world, Gem, (in RenderFrame _, RenderGraph _) => world.Render())],
            Trace trace =>
            [
                RenderStep.Create(
                    trace,
                    Gem,
                    (in RenderFrame _, RenderGraph _, in TraceInput input) => trace.Render(input),
                    static inputs => new TraceInput(inputs.Get<View>())
                ),
            ],
            Shade shade =>
            [
                RenderStep.Create(
                    shade,
                    Gem,
                    (in RenderFrame _, RenderGraph _, in ShadeInput input) => shade.Render(input),
                    static inputs => new ShadeInput(inputs.Get<View>(), inputs.Find<Light>())
                ),
            ],
            Lost lost =>
            [
                RenderStep.Create(
                    lost,
                    Gem,
                    (in RenderFrame _, RenderGraph _, in EggInput _) => lost.Render(),
                    static inputs => new EggInput(inputs.Get<Light>())
                ),
            ],
            Overlay overlay => [RenderStep.Create(overlay, Gem, (in RenderFrame _, RenderGraph _) => overlay.Render())],
            Egg egg =>
            [
                RenderStep.Create<EggInput, View>(
                    egg,
                    Gem,
                    static (in RenderFrame _, RenderGraph _, in EggInput input) => new View(input.Light.Id),
                    static inputs => new EggInput(inputs.Get<Light>())
                ),
            ],
            Hen hen =>
            [
                RenderStep.Create<HenInput, Light>(
                    hen,
                    Gem,
                    static (in RenderFrame _, RenderGraph _, in HenInput input) => new Light(input.View.Id),
                    static inputs => new HenInput(inputs.Get<View>())
                ),
            ],
            _ => [],
        };

    private readonly record struct View(int Id);

    private readonly record struct Light(int Id);

    private readonly record struct TraceInput(View View);

    private readonly record struct ShadeInput(View View, Light? Light);

    private readonly record struct EggInput(Light Light);

    private readonly record struct HenInput(View View);

    private sealed class Plain;

    private sealed class World(List<string> calls, View? made)
    {
        public View? Render()
        {
            calls.Add(nameof(World));

            return made;
        }
    }

    private sealed class Trace(List<string> calls)
    {
        public Light? Render(in TraceInput input)
        {
            calls.Add(nameof(Trace));

            return new Light(input.View.Id + 1);
        }
    }

    private sealed class Shade(List<string> calls)
    {
        public ShadeInput? Taken { get; private set; }

        public void Render(in ShadeInput input)
        {
            calls.Add(nameof(Shade));
            Taken = input;
        }
    }

    private sealed class Lost(List<string> calls)
    {
        public void Render() => calls.Add(nameof(Lost));
    }

    private sealed class Overlay(List<string> calls)
    {
        public void Render() => calls.Add(nameof(Overlay));
    }

    private sealed class Egg;

    private sealed class Hen;
}
