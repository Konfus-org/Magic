using System.Linq;
using Magic.CLI;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Platform;
using Magic.Projects;
using Magic.Scripting;
using Magic.Setting;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic;

/// <summary>
/// One run of the engine: it owns each part of Core by name, and the gems of the run.
/// </summary>
/// <remarks>
/// The constructor opens the run: it makes the parts in the order that is written there, then the gems.
/// <see cref="Disposable.Dispose"/> closes the run: it ends what was made, last made first. A restart is a new app.
/// What lasts for the process is in <see cref="Process"/>.
/// </remarks>
public sealed class App : Disposable
{
    internal App(
        AppProcess process,
        KeptSettings keptSettings,
        IFileSystem files,
        Folders folders,
        ITerminal terminal,
        Assert assert,
        TimeProvider time,
        Log log,
        IReadOnlyList<RegisteredGem> gems
    )
    {
        Process = process;
        Log = log;
        Time = time;
        Files = files;
        Folders = folders;
        Assert = assert;
        Terminal = terminal;

        // Made first, so that they end last: a log sink of a gem gets each line of its run.
        LogSinks = Track(new LogSinks(log));
        Services = new Services();

        // The metrics and their sampler come before the parts that they measure, so that the sampler listens before
        // an importer or the world loads.
        Metrics = Track(new Metrics());
        MetricsSampler = Track(new MetricsSampler(Metrics, time, log));
        Events = new EventCoordinator();
        Threads = new Threads(log);

        // The JSON dialect reads the types of each gem and never changes, so it is made before a gem is.
        Handles = new HandleRecords();
        ComponentTypes = new ComponentTypes();
        TagNames = new TagNames();
        MaterialSets = new MaterialSets(time);
        ScriptValueSets = new ScriptValueSets();
        Json = new JsonDialect(
            [.. Registration.Core.Given.Contexts, .. gems.SelectMany(static gem => gem.Given.Contexts)],
            Handles,
            new ComponentJsonConverter(ComponentTypes),
            new MaterialSetJsonConverter(MaterialSets),
            new ScriptContainerJsonConverter(ScriptValueSets)
        );
        Settings = new Settings(process, files, folders, Json, keptSettings, log);

        AssetCache = new AssetCache(files, folders, process, time, log);
        Assets = Track(new Assets(files, folders, Json, Handles, AssetCache, Events, Metrics, process, time, log));
        World = Track(
            new World(Assets, Events, Threads, process, Metrics, MaterialSets, ScriptValueSets, Json, time, log)
        );

        RenderState = new RenderState(log);
        RenderGraph = new RenderGraph(RenderState, log);
        RenderSteps = new RenderSteps(RenderState, Metrics, time);
        Frames = Track(new FrameHandoff(Threads));
        DebugViews = new DebugViews(log);
        ScriptTypes = new ScriptTypes();
        Commands = new Commands(files, Json, log);

        Gems = Track(new Gems(gems, this));
    }

    /// <summary>
    /// What lasts for the process: the project, the mode, and whether the process goes on.
    /// </summary>
    public AppProcess Process { get; }

    public Log Log { get; }

    public TimeProvider Time { get; }

    public IFileSystem Files { get; }

    public Folders Folders { get; }

    public Assert Assert { get; }

    public ITerminal Terminal { get; }

    /// <summary>
    /// What one gem gives to another gem, by type.
    /// </summary>
    /// <remarks>
    /// Core's own parts are the named members of the app.
    /// </remarks>
    public Services Services { get; }

    public Metrics Metrics { get; }

    public EventCoordinator Events { get; }

    public Threads Threads { get; }

    public ComponentTypes ComponentTypes { get; }

    public TagNames TagNames { get; }

    public MaterialSets MaterialSets { get; }

    public ScriptValueSets ScriptValueSets { get; }

    /// <summary>
    /// The JSON dialect of the run, which reads the types of Core and of each gem of the run.
    /// </summary>
    public JsonDialect Json { get; }

    /// <summary>
    /// The settings of the gems of the run. Their values stay across a restart.
    /// </summary>
    public Settings Settings { get; }

    public AssetCache AssetCache { get; }

    public Assets Assets { get; }

    public World World { get; }

    public RenderGraph RenderGraph { get; }

    public DebugViews DebugViews { get; }

    public ScriptTypes ScriptTypes { get; }

    /// <summary>
    /// The window that the run draws into, or null when the run is headless.
    /// </summary>
    /// <remarks>
    /// The gem that provides the window owns it. It is set as soon as that gem is made, so a gem that reads it in its
    /// constructor takes an <see cref="IWindow"/>? too, which makes it after the gem that provides the window.
    /// </remarks>
    public IWindow? Window { get; internal set; }

    /// <summary>
    /// The name that the window shows (<see cref="AppProcess.Name"/>).
    /// </summary>
    public string Name => Process.Name;

    /// <summary>
    /// The project of the run. A different project ends the run (<see cref="AppProcess.Project"/>).
    /// </summary>
    public Project? Project
    {
        get => Process.Project;
        set => Process.Project = value;
    }

    /// <summary>
    /// The app that started Magic, or null when Magic runs alone.
    /// </summary>
    public AppOwner? Owner => Process.Owner;

    /// <summary>
    /// Whether the run was asked to run without a window. A change ends the run (<see cref="AppProcess.IsHeadless"/>).
    /// </summary>
    public bool IsHeadless
    {
        get => Process.IsHeadless;
        set => Process.IsHeadless = value;
    }

    /// <summary>
    /// A token that is canceled when the run ends.
    /// </summary>
    public CancellationToken Lifetime => Process.Lifetime;

    internal LogSinks LogSinks { get; }

    internal MetricsSampler MetricsSampler { get; }

    internal HandleRecords Handles { get; }

    internal RenderState RenderState { get; }

    internal RenderSteps RenderSteps { get; }

    internal FrameHandoff Frames { get; }

    internal Commands Commands { get; }

    internal Gems Gems { get; }

    /// <summary>
    /// Ends the process at once with code 0, as <paramref name="asker"/> asks (<see cref="AppProcess.ExitNow"/>).
    /// </summary>
    public void ExitNow(string asker) => Process.ExitNow(asker);

    /// <summary>
    /// Ends the run and then the process (<see cref="AppProcess.Exit"/>).
    /// </summary>
    public void Exit() => Process.Exit();

    /// <summary>
    /// Ends the run. Magic then runs the project again (<see cref="AppProcess.Restart"/>).
    /// </summary>
    public void Restart() => Process.Restart();
}
