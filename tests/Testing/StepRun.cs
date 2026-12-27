using System.Collections.Immutable;
using Magic.Debugging;
using Magic.Gem;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Testing;

/// <summary>
/// The render graph over the GPU in memory, for the test of a render step that the test calls itself.
/// </summary>
/// <remarks>
/// A test makes the part of a gem, begins a frame, calls the step with inputs of its own, and presents the frame to
/// see the passes that the step recorded. No gem's step runs by itself, so the frame holds only what the test called.
/// </remarks>
public sealed class StepRun : Disposable
{
    private readonly TestRun _run;

    private readonly RenderState _state;

    private readonly Lines _lines = new();

    private uint _frameIndex;

    /// <summary>
    /// Starts a run with the gems that <paramref name="gems"/> register beside the GPU in memory.
    /// </summary>
    public StepRun(params ReadOnlySpan<Action<GemDescription>> gems)
        : this([], gems) { }

    /// <summary>
    /// Starts a run whose project holds <paramref name="assets"/>.
    /// </summary>
    public StepRun(ImmutableArray<TestAsset> assets, params ReadOnlySpan<Action<GemDescription>> gems)
    {
        _run = new TestRun(
            assets,
            [
                gem =>
                    gem.Provides<IGraphicsApi>(_ => Api)
                        .Provides<IShaderCompiler>(static _ => new FakeShaderCompiler()),
                .. gems,
            ]
        );
        Track(_run);
        _state = _run.Get<RenderState>();
        Track(_run.Get<Log>().Register(_lines));
    }

    /// <summary>
    /// The GPU of the run.
    /// </summary>
    public FakeGraphicsApi Api { get; } = new() { Window = new(64, 32) };

    /// <summary>
    /// The graph that a step records into.
    /// </summary>
    public RenderGraph Graph => _run.Get<RenderGraph>();

    /// <summary>
    /// The assets of the run, which know no shader file: a step asks for its shaders by their names all the same.
    /// </summary>
    public Assets Assets => _run.Get<Assets>();

    /// <summary>
    /// The log of the run.
    /// </summary>
    public Log Log => _run.Get<Log>();

    /// <summary>
    /// The lines that the run logged since it started.
    /// </summary>
    public IReadOnlyList<string> Lines => _lines.Messages;

    /// <summary>
    /// The part or the service of the type <typeparamref name="T"/>.
    /// </summary>
    public T Get<T>()
        where T : class => _run.Get<T>();

    /// <summary>
    /// Begins the next frame, at the time <paramref name="sec"/>, for the view <paramref name="view"/>.
    /// </summary>
    public RenderFrame BeginFrame(double sec = 0, int view = 0, DebugView? debugView = null)
    {
        _state.BeginFrame();
        Frame frame = new()
        {
            Index = _frameIndex++,
            AppSec = sec,
            AppDeltaSec = 0,
            SimSec = sec,
            SimDeltaSec = 0,
        };

        return new RenderFrame(frame, view, debugView, _state);
    }

    /// <summary>
    /// Presents the passes that were recorded since the last frame, and gives them in the order that they run.
    /// </summary>
    public IReadOnlyList<GpuPass> Present()
    {
        _run.Get<GpuResources>().Present(Graph.Finish());

        return Api.Passes;
    }

    /// <summary>
    /// Forgets what the frames before drew, as the <c>flush</c> command does.
    /// </summary>
    public void Flush() => _run.Get<GpuResources>().Flush();

    /// <summary>
    /// Runs what is posted to the engine threads until <paramref name="done"/> holds.
    /// </summary>
    public void UpdateUntil(Func<bool> done) => _run.UpdateUntil(done);
}
