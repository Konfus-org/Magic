using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Magic.CLI;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Events;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Projects;
using Magic.Setting;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Testing;

/// <summary>
/// One run of Magic for a test, over a file system in memory and with no GPU.
/// </summary>
/// <remarks>
/// It holds Core's parts and the parts of the gems that the test gives, made as a run makes them. A test of a gem
/// cannot make Core's objects, as only Core can. Each object here is the real one. The thread that makes the run is
/// each engine thread, so a test that uses the world stays on that thread: it does not await, and it waits for a task
/// with <see cref="Wait{T}"/>. Dispose the run at the end of the test.
/// </remarks>
public sealed class TestRun : Disposable
{
    /// <summary>
    /// The folder of the project of the run, which holds its assets.
    /// </summary>
    public const string ProjectFolder = "Tests";

    // More frames than work on another thread needs to end on any machine, and few enough that a fault shows soon.
    private const int FrameLimit = 10_000;

    private readonly App _app;

    private readonly Gems _gems;

    private uint _frameIndex;

    /// <summary>
    /// Starts a run with the gems that <paramref name="gems"/> register, in that order.
    /// </summary>
    public TestRun(params ReadOnlySpan<Action<GemDescription>> gems)
        : this([], gems) { }

    /// <summary>
    /// Starts a run whose project holds <paramref name="assets"/>, with the gems that <paramref name="gems"/>
    /// register, in that order.
    /// </summary>
    /// <remarks>
    /// The files are there before the run indexes its project, as the files of a project are on the disk before a run
    /// starts. So they are no change, as a file of <see cref="WriteAsset{T}(string, ulong, string)"/> is.
    /// </remarks>
    public TestRun(ImmutableArray<TestAsset> assets, params ReadOnlySpan<Action<GemDescription>> gems)
        : this(new TestProject { Assets = assets }, gems) { }

    /// <summary>
    /// Starts a run that opens <paramref name="project"/>, with the gems that <paramref name="gems"/> register, in that
    /// order.
    /// </summary>
    public TestRun(TestProject project, params ReadOnlySpan<Action<GemDescription>> gems)
    {
        ArgumentNullException.ThrowIfNull(project);
        Files = project.Files;
        Files.CreateDirectory(Folders.Resources);
        Files.CreateDirectory(ProjectFolder);
        foreach (TestAsset asset in project.Assets)
        {
            Write(asset.Gem ?? ProjectFolder, asset);
        }

        foreach (TestAsset asset in project.BuiltIn)
        {
            Write(Folders.Resources, asset);
        }

        Log log = new(Time);
        Track(log.Register(Logged));
        Project opened = new()
        {
            Name = ProjectFolder,
            Gems = [],
            EntryPoint = project.EntryPoint,
            Player = project.Player,
            Path = IFileSystem.Combine(ProjectFolder, "Tests.magic"),
        };
        _app = new App(Time, code => ExitCode = code, log)
        {
            IsHeadless = project.IsHeadless,
            Owner = project.Owner,
            Project = opened with { LoadingScreen = project.LoadingScreen ?? opened.LoadingScreen },
        };
        Track(_app);

        // A new project ends the run that was. The next run starts here, as the host starts it.
        _app.Start();
        Services.Add(log);
        Services.Add(new Assert(Folders, Time, log));
        Services.Add(_app);
        Services.Add(new Settings(_app, Files, Folders, JsonDialect.CreateCore(), canRestart: true, log));
        Services.Add<IFileSystem>(Files);
        Services.Add(Folders);
        Services.Add<TimeProvider>(Time);
        Services.Add<ITerminal>(Terminal);
        List<RegisteredGem> registered = [];
        foreach (string gem in project.Assets.Select(static asset => asset.Gem).OfType<string>().Distinct())
        {
            registered.Add(CreateGem(gem, static _ => { }, gem));
        }

        foreach (Action<GemDescription> register in gems)
        {
            registered.Add(CreateGem($"Gem{registered.Count + 1}", register));
        }

        _gems = new Gems(registered, Services);
        Track(_gems);
    }

    /// <summary>
    /// The disk of the run.
    /// </summary>
    public MemoryFileSystem Files { get; }

    /// <summary>
    /// Where the run has its folders on its disk.
    /// </summary>
    public Folders Folders { get; } = TestFolders.Create();

    /// <summary>
    /// The code that the process was to end with at once, which a test does not do; null before.
    /// </summary>
    public int? ExitCode { get; private set; }

    /// <summary>
    /// The lines that the run logged.
    /// </summary>
    public Lines Logged { get; } = new();

    /// <summary>
    /// The clock of the run, which the test moves on.
    /// </summary>
    public FakeTime Time { get; } = new();

    /// <summary>
    /// The terminal of the run, which gives the lines that a test enters.
    /// </summary>
    public FakeTerminal Terminal { get; } = new();

    /// <summary>
    /// The services of the run: Core's parts and the parts of the gems.
    /// </summary>
    public Services Services { get; } = new();

    /// <summary>
    /// The frame at the time <paramref name="sec"/>, with the index <paramref name="index"/>, which brings no events.
    /// </summary>
    public static Frame CreateFrame(double sec = 0, uint index = 0) =>
        new()
        {
            Index = index,
            AppSec = sec,
            AppDeltaSec = 0,
            SimSec = sec,
            SimDeltaSec = 0,
        };

    /// <summary>
    /// The part or the service of the type <typeparamref name="T"/>.
    /// </summary>
    public T Get<T>()
        where T : class => Services.Get<T>();

    /// <summary>
    /// The next frame, <paramref name="deltaSec"/> after the one before it, with the events that were published
    /// since then.
    /// </summary>
    public Frame CreateNextFrame(double deltaSec = 0)
    {
        uint index = _frameIndex++;

        return new Frame
        {
            Index = index,
            AppSec = index * deltaSec,
            AppDeltaSec = deltaSec,
            SimSec = index * deltaSec,
            SimDeltaSec = deltaSec,
            Events = Get<EventCoordinator>().Take(),
        };
    }

    /// <summary>
    /// Opens the first domain of the project, as the host does when a run starts, and runs frames until it is open.
    /// </summary>
    public void StartWorld()
    {
        BeginWorld();
        UpdateUntil(() => Get<World>().Started.IsCompleted);
    }

    /// <summary>
    /// Starts the world from what the last run saved in <paramref name="restorePoint"/>, as the host does after a
    /// restart, and runs frames until it is open.
    /// </summary>
    public void RestartWorld(Result<byte[]> restorePoint)
    {
        Get<World>().Start(Task.FromResult(restorePoint), progress: null, CancellationToken.None);
        UpdateUntil(() => Get<World>().Started.IsCompleted);
    }

    /// <summary>
    /// Saves the world, and runs frames until it is saved.
    /// </summary>
    public byte[] SaveWorld()
    {
        Task<Result<byte[]>> saving = Get<World>().SaveAsync(CancellationToken.None);
        UpdateUntil(() => saving.IsCompleted);
        Result<byte[]> saved = Wait(saving);

        return saved.Ok ? saved.Value : throw new InvalidOperationException($"The save failed: {saved.Error}");
    }

    /// <summary>
    /// Starts to open the first domain of the project, and runs no frame.
    /// </summary>
    public void BeginWorld() => Get<World>().Start(restorePoint: null, progress: null, CancellationToken.None);

    /// <summary>
    /// Runs the update hooks of the gems.
    /// </summary>
    public void Update(in Frame frame) => _gems.Update(frame);

    /// <summary>
    /// Runs frames of the update hooks, and what is posted to the engine threads between them, until
    /// <paramref name="done"/> holds.
    /// </summary>
    /// <remarks>
    /// Work that another thread ends, such as a load, has no frame in which it must arrive. A test waits for its
    /// result with this method, and not for a count of frames.
    /// </remarks>
    public void UpdateUntil(Func<bool> done)
    {
        ArgumentNullException.ThrowIfNull(done);
        SpinWait spin = default;
        for (int frame = 0; !done(); frame++)
        {
            if (frame == FrameLimit)
                throw new TimeoutException($"What the test waits for did not come in {FrameLimit} frames.");

            Pump();

            // As the host does when a frame starts, so that a load of the world goes on.
            Get<World>().Pump();
            Frame next = CreateNextFrame();
            Update(next);
            Draw(next);
            spin.SpinOnce();
        }
    }

    /// <summary>
    /// Each entity of the world.
    /// </summary>
    public ImmutableArray<Entity> GetEntities()
    {
        ImmutableArray<Entity>.Builder entities = ImmutableArray.CreateBuilder<Entity>();
        foreach (EcsChunk chunk in Get<World>().Query())
        {
            entities.AddRange(chunk.Entities);
        }

        return entities.ToImmutable();
    }

    /// <summary>
    /// Runs the hooks of the fixed step of the gems.
    /// </summary>
    public void FixedUpdate(in Frame frame) => _gems.FixedUpdate(frame);

    /// <summary>
    /// Runs the late update hooks of the gems.
    /// </summary>
    public void LateUpdate(in Frame frame) => _gems.LateUpdate(frame);

    /// <summary>
    /// Runs the render steps of the gems and presents their passes, as the render thread does with a frame.
    /// </summary>
    /// <remarks>
    /// The world of the frame is the one that the last <see cref="LateUpdate"/> gave.
    /// </remarks>
    public void Render(in Frame frame) => _gems.Render(frame);

    /// <summary>
    /// Writes an asset file with its sidecar into the project of the run, and tells the assets that it changed.
    /// </summary>
    public AssetHandle<T> WriteAsset<T>(string name, ulong id, string text)
        where T : IAsset<T>
    {
        Get<Assets>().Reload([Write(ProjectFolder, new TestAsset(name, id, typeof(T).Name, text))]);

        return new AssetHandle<T>(id);
    }

    /// <summary>
    /// Deletes an asset file of the project of the run with its sidecar, and tells the assets that it is gone.
    /// </summary>
    /// <remarks>
    /// A load of the asset then fails, also while something holds what loaded before. A load of a broken file does not
    /// always: it gives what loaded before while the garbage collector has not taken it.
    /// </remarks>
    public void DeleteAsset(string name)
    {
        string file = IFileSystem.Combine(ProjectFolder, name);
        Files.Delete(file);
        Files.Delete(file + IndexedFile.Sidecar);
        Get<Assets>().Reload([file]);
    }

    /// <summary>
    /// Runs what is posted to the engine threads until <paramref name="task"/> ends, as the main loop does between
    /// the frames, and gives its result.
    /// </summary>
    [SuppressMessage(
        "Usage",
        "VSTHRD002:Avoid problematic synchronous waits",
        Justification = "The task has ended when its result is read, so the call waits for nothing."
    )]
    public T Wait<T>(Task<T> task)
    {
        ArgumentNullException.ThrowIfNull(task);
        SpinWait spin = default;
        while (!task.IsCompleted)
        {
            Pump();
            spin.SpinOnce();
        }

        return task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Runs what is posted to the engine threads until <paramref name="task"/> ends, and throws what it threw.
    /// </summary>
    public void Wait(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);
        Wait(EndAsync());

        async Task<bool> EndAsync()
        {
            await task.ConfigureAwait(false);

            return true;
        }
    }

    // A gem as the host finds it. Its parts are what register gives, and resources is its folder of assets.
    internal static RegisteredGem CreateGem(string name, Action<GemDescription> register, string? resources = null) =>
        new(name, "Tests", string.Empty, new Version(1, 0, 0), GemDescription.Describe(name, register), [], resources);

    // Hands the frame to the thread that draws, which this thread is too. With no GPU, nothing is drawn.
    private void Draw(in Frame frame)
    {
        FrameHandoff frames = Get<FrameHandoff>();
        frames.Publish(frame.Index);
        frames.Take();
        frames.MarkDrawn();
    }

    private void Pump()
    {
        Threads threads = Get<Threads>();
        foreach (EngineThread thread in Enum.GetValues<EngineThread>())
        {
            threads.Pump(thread);
        }
    }

    // Writes an asset file with its sidecar into the folder, and gives the path of the file.
    private string Write(string folder, TestAsset asset)
    {
        string file = IFileSystem.Combine(folder, asset.Name);
        Files.WriteText(file, asset.Text);
        Files.WriteText(file + IndexedFile.Sidecar, $$"""{ "id": {{asset.Id}}, "type": "{{asset.Type}}" }""");

        return file;
    }
}
