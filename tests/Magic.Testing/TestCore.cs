using Magic.Ecs;
using Magic.Events;
using Magic.Files;
using Magic.Media;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Testing;

/// <summary>
/// Core's objects for one test, over a file system in memory: a test of a gem cannot make them, as only Core can.
/// </summary>
/// <remarks>
/// Each object is the real one. The thread of the test is each engine thread, so nothing runs in the background but
/// the loads of the assets. Dispose it at the end of the test.
/// </remarks>
public sealed class TestCore : Disposable
{
    /// <summary>
    /// Makes Core's objects. The world is made over <paramref name="ecs"/> and <paramref name="serializer"/>, which
    /// gems provide in a run.
    /// </summary>
    public TestCore(IEcs? ecs = null, ISaveSerializer? serializer = null)
    {
        App = new App();
        Assets = new Assets(Files, new BuildCache(Files, App), Events, App);
        World = new World(Assets, Events, Threads, App, ecs, serializer);
        Track(App);
        Track(Assets);
        Track(World);
        Services.Add<IFileSystem>(Files);
        Services.Add(App);
        Services.Add(Events);
        Services.Add(Threads);
        Services.Add(Assets);
        Services.Add(World);
    }

    /// <summary>
    /// The disk of the test.
    /// </summary>
    public MemoryFileSystem Files { get; } = new();

    /// <summary>
    /// The application, with no project.
    /// </summary>
    public App App { get; }

    /// <summary>
    /// The events of the frame.
    /// </summary>
    public EventCoordinator Events { get; } = new();

    /// <summary>
    /// The engine threads, each of which is the thread of the test.
    /// </summary>
    public Threads Threads { get; } = new();

    /// <summary>
    /// The assets, with no importer and no folder.
    /// </summary>
    public Assets Assets { get; }

    /// <summary>
    /// The world, with no domain.
    /// </summary>
    public World World { get; }

    /// <summary>
    /// The services of a run, with each object of this one. A test adds what its gem takes.
    /// </summary>
    public Services Services { get; } = new();

    /// <summary>
    /// Adds <paramref name="service"/> for the parts that take a <typeparamref name="T"/>.
    /// </summary>
    public void Add<T>(T service)
        where T : class => Services.Add(service);
}
