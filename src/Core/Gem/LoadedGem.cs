using System.Collections.Immutable;
using Magic.Debugging;
using Magic.Graphics.Steps;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Gem;

// A gem of one run, from its load to its end: what it is, what its registration gave, and what it runs in this run.
// Each run makes its gems new, so no gem carries what the run before left.
//
// Its name is as the project lists it. When its project says nothing, its author is its name, its description is
// empty and its version is 1.0.0. It loads after the listed gems that its code references. The folder of its own
// assets is null when it has none.
internal sealed class LoadedGem(
    string name,
    string author,
    string description,
    Version version,
    GemRegistration registration,
    IReadOnlyList<string> references,
    string? resources
)
{
    public string Name => name;

    public string Author => author;

    public string Description => description;

    public Version Version => version;

    public GemRegistration Registration => registration;

    public IReadOnlyList<string> References => references;

    public string? Resources => resources;

    // What it runs each frame, by the kind of hook, each kind in the order of its calls.
    public Dictionary<Metrics.Hook, ImmutableArray<FrameHook>> Hooks { get; set; } = [];

    // The render steps that it registered.
    public ImmutableArray<RenderStep> Steps { get; set; } = [];

    // The parts that hook into the loading of a domain, which register when every gem renders.
    public List<IHookIntoDomainLoading> LoadingHooks { get; } = [];

    // The parts that hook into a save of the world, which register when every gem is made.
    public List<IHookIntoWorldSave> SaveHooks { get; } = [];

    // Its components stay registered until it ends, or until it fails to start.
    public Subscription Components { get; set; } = Subscription.None;

    // A part of it was not made, or it threw in a hook and no longer runs. Its made parts still end with the
    // others.
    public bool HasFailed { get; set; }
}
