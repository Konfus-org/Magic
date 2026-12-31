using System.Collections.Immutable;
using Magic.Debugging;
using Magic.Graphics.Steps;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Gem;

// A gem of a run from its registration to its end.
internal sealed class StartedGem(RegisteredGem registered)
{
    public RegisteredGem Registered => registered;

    public string Name => registered.Name;

    public GemDescription Given => registered.Given;

    // What it runs each frame, by the kind of hook, each kind in the order of its calls.
    public Dictionary<Metrics.Hook, ImmutableArray<FrameHook>> Hooks { get; set; } = [];

    // The render steps that it registered.
    public ImmutableArray<RenderStep> Steps { get; set; } = [];

    // The parts that hook into the loading of a domain, which register when every gem renders.
    public List<IHookIntoDomainLoading> LoadingHooks { get; } = [];

    // The parts that hook into a save of the world, which register when every gem is made.
    public List<IHookIntoWorldSave> SaveHooks { get; } = [];

    // Its components stay registered until it ends, or until it fails to start. Core's own are never removed.
    public Subscription Components { get; set; } = Subscription.None;

    // A part of it was not made, or it threw in a hook and no longer runs. Its made parts still end with the
    // others.
    public bool HasFailed { get; set; }
}
