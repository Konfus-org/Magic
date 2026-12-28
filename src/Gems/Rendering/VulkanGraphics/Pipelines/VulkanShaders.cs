using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Threading;
using Magic.Utils;

namespace Magic.VulkanGraphics.Pipelines;

/// <summary>
/// Compiles the shaders that the graph's passes name, and builds their compute and draw pipelines on the first ask.
/// </summary>
/// <remarks>
/// Each shader compiles for Vulkan on its first ask, and a compute shader is then built into its pipeline. Each draw
/// pipeline is built on its first draw, with its shaders and its target formats. A draw pipeline that no pass asks
/// for in <see cref="UnusedSec"/> seconds and <see cref="UnusedFrameCount"/> frames is destroyed. Call it only on the render thread. The
/// compiles run on a worker.
/// </remarks>
internal sealed class VulkanShaders : Disposable
{
    // Seconds, so that a pass that pauses for a while does not build its pipeline again at any frame rate. The seconds
    // start at the end of the last frame with an ask.
    private const double UnusedSec = 10;

    // Frames too: where a frame takes seconds, a pass that draws each few frames would build its pipeline again each
    // time, and the builds make the frames slower still.
    private const int UnusedFrameCount = 120;

    private readonly IShaderCompiler _compiler;

    private readonly IVulkanPipelines _pipelines;

    private readonly Func<GpuTexture, GpuFormat> _getFormat;

    private readonly Action<VulkanPipeline> _destroy;

    private readonly Threads _threads;

    private readonly TimeProvider _time;

    private readonly Log _log;

    private readonly Dictionary<ShaderEntry, VulkanShader> _shaders = [];

    // By shaders and target formats, one byte for each color target. None for a pipeline that did not build.
    private readonly Dictionary<(DrawShaders Shaders, ulong Colors, GpuFormat Depth), Asked> _drawPipelines = [];

    // Ends the running compiles when the provider goes, so nothing is built for a device that is gone.
    private readonly CancellationTokenSource _stopping = new();

    // Counts the builds of draw pipelines that still have to end on a worker, and one more until the dispose.
    private readonly CountdownEvent _builds = new(1);

    /// <param name="compiler">Compiles the shaders.</param>
    /// <param name="pipelines">Builds the pipelines from the compiled shaders.</param>
    /// <param name="getFormat">
    /// Gets the format of a target; <see cref="GpuFormat.Unknown"/> for a texture that is gone.
    /// </param>
    /// <param name="destroy">Destroys a pipeline once the frames that use it are done.</param>
    /// <param name="threads">Brings what a worker built to the render thread.</param>
    /// <param name="time">Tells how long no pass asked for a pipeline.</param>
    /// <param name="log">Gets what did not build.</param>
    public VulkanShaders(
        IShaderCompiler compiler,
        IVulkanPipelines pipelines,
        Func<GpuTexture, GpuFormat> getFormat,
        Action<VulkanPipeline> destroy,
        Threads threads,
        TimeProvider time,
        Log log
    )
    {
        _compiler = compiler;
        _pipelines = pipelines;
        _getFormat = getFormat;
        _destroy = destroy;
        _threads = threads;
        _time = time;
        _log = log;

        // Tracked items run last first: the cancel, the wait for the builds that it did not stop, then the dispose.
        Track(_stopping);
        Track(_builds);
        Track(WaitForBuilds);
        Track(_stopping.Cancel);
    }

    /// <summary>
    /// The state of the shader: loading too while a pipeline that draws with it is built on a worker, so that a gem
    /// leaves its passes out for the frames that it takes.
    /// </summary>
    /// <remarks>
    /// It is reloading while it compiles again, and then while a pipeline that drew with it is built again. What was
    /// built before stays in use until then, so a gem that keeps a picture draws it only from a shader that is ready.
    /// </remarks>
    public GpuState GetState(in ShaderEntry entry)
    {
        VulkanShader shader = GetOrStart(entry);
        if (shader.State.IsUsable && !shader.IsUsable)
            return GpuState.Failed;

        if (shader.State != GpuState.Ready)
            return shader.State;

        if (shader.BuildingPipelineCount > 0)
            return GpuState.Loading;

        return shader.RebuildingPipelineCount > 0 ? GpuState.Reloading : GpuState.Ready;
    }

    /// <summary>
    /// Gets the shader after it is built; null while it compiles for the first time or after it failed.
    /// </summary>
    public VulkanShader? Get(in ShaderEntry entry) => GetOrStart(entry) is { IsUsable: true } shader ? shader : null;

    /// <summary>
    /// Gets the pipeline that <paramref name="shaders"/> draw into <paramref name="targets"/> with, and starts to build
    /// it on a worker at the first ask after both shaders are compiled.
    /// </summary>
    /// <remarks>
    /// It gives none until the build ends, and after a failed build. A failed build also fails the pixel shader, until
    /// one of the two shaders compiles again. When one of the two compiles again, the pipeline is built again with no
    /// ask, and the old one draws meanwhile.
    /// </remarks>
    public VulkanPipeline? Get(in DrawShaders shaders, in GpuRenderTargets targets)
    {
        if (Get(shaders.Vertex)?.Compiled is not { } vertex || Get(shaders.Pixel)?.Compiled is not { } pixel)
            return null;

        ulong colors = 0;
        for (int i = 0; i < targets.ColorCount; i++)
        {
            colors |= (ulong)_getFormat(targets.GetColorTarget(i).Texture) << (8 * i);
        }

        GpuFormat depth = targets.Depth is { } target ? _getFormat(target.Texture) : GpuFormat.Unknown;
        ref Asked kept = ref CollectionsMarshal.GetValueRefOrAddDefault(
            _drawPipelines,
            (shaders, colors, depth),
            out bool wasAsked
        );
        kept.IsAsked = true;
        if (wasAsked)
            return kept.Pipeline;

        kept.ColorFormats = GetFormats(targets);
        StartBuild((shaders, colors, depth), ref kept, vertex, pixel);

        return null;
    }

    /// <summary>
    /// Compiles again each shader whose module or type argument is the asset with the id <paramref name="id"/>, as
    /// its file changed.
    /// </summary>
    /// <remarks>
    /// Each stays in use as it is until its new build lands, then the draw pipelines built from it are built again.
    /// </remarks>
    public void Reload(ulong id)
    {
        List<(ShaderEntry Entry, VulkanShader Shader)> changed = [];
        foreach ((ShaderEntry entry, VulkanShader shader) in _shaders)
        {
            if (entry.Module.Id != id && !entry.TypeArguments.Any(argument => argument.Module.Id == id))
                continue;

            shader.CompileCount++;
            // One that failed has nothing in use, so it is loading as at its first ask: a gem that asks for the state
            // one time after the edit must not take the old failure for that of the repair.
            if (shader.State == GpuState.Ready)
                shader.State = GpuState.Reloading;
            else if (shader.State == GpuState.Failed)
                shader.State = GpuState.Loading;

            changed.Add((entry, shader));
        }

        // After each of them has its state, as a fast compile can land before this returns, and then builds each
        // pipeline whose two shaders are ready.
        foreach ((ShaderEntry entry, VulkanShader shader) in changed)
        {
            CompileAsync(entry, shader).FireAndForget(_log);
        }
    }

    /// <summary>
    /// Destroys each draw pipeline that no pass asked for in the last <see cref="UnusedSec"/> seconds and <see cref="UnusedFrameCount"/> frames, after the frames
    /// in flight are done with it.
    /// </summary>
    /// <remarks>
    /// Call it one time a frame, after the frame's asks.
    /// </remarks>
    public void DestroyUnused()
    {
        int destroyed = 0;
        long now = _time.GetTimestamp();
        long unusedTicks = (long)(UnusedSec * _time.TimestampFrequency);
        foreach ((DrawShaders Shaders, ulong, GpuFormat) key in _drawPipelines.Keys)
        {
            // No pass asks for a pipeline while its first build runs, as its shader is loading then. Its time with no
            // ask starts when it is built, or a build that takes long is thrown away and started again without end.
            ref Asked entry = ref CollectionsMarshal.GetValueRefOrNullRef(_drawPipelines, key);
            if (entry.IsAsked || entry.IsBuilding)
            {
                entry.IsAsked = false;
                entry.Timestamp = now;
                entry.UnusedFrameCount = 0;

                continue;
            }

            entry.UnusedFrameCount++;
            if (entry.UnusedFrameCount < UnusedFrameCount || now - entry.Timestamp < unusedTicks)
                continue;

            Asked unused = entry;
            _drawPipelines.Remove(key);
            if (unused.IsRebuilding)
                GetOrStart(key.Shaders.Pixel).RebuildingPipelineCount--;

            if (unused.Pipeline is not { } removed)
                continue;

            _destroy(removed);
            destroyed++;
        }

        if (destroyed > 0)
            _log.Info($"Destroyed {destroyed} pipelines unused for {UnusedSec} s; {_pipelines.Count} live.");
    }

    // Starts the build of a draw pipeline from the two shaders. With no pipeline before it, this is a first build, so
    // the pixel shader is loading and a failure fails it.
    private void StartBuild(
        (DrawShaders Shaders, ulong Colors, GpuFormat Depth) key,
        ref Asked kept,
        CompiledShader vertex,
        CompiledShader pixel
    )
    {
        kept.IsStale = false;
        bool isRebuild = kept.Pipeline is not null;
        kept.IsBuilding = !isRebuild;
        if (!isRebuild)
            GetOrStart(key.Shaders.Pixel).BuildingPipelineCount++;

        BuildDrawAsync(key, vertex, pixel, kept.ColorFormats, isRebuild).FireAndForget(_log);
    }

    // Starts the build of each draw pipeline that is stale, once neither of its shaders compiles: the two often
    // change together, and a pipeline from the new code of one and the old code of the other can be wrong.
    private void BuildStale()
    {
        foreach ((DrawShaders Shaders, ulong Colors, GpuFormat Depth) key in _drawPipelines.Keys)
        {
            ref Asked kept = ref CollectionsMarshal.GetValueRefOrNullRef(_drawPipelines, key);
            if (!kept.IsStale)
                continue;

            VulkanShader vertex = GetOrStart(key.Shaders.Vertex);
            VulkanShader pixel = GetOrStart(key.Shaders.Pixel);
            if (
                vertex is { State: GpuState.Ready, Compiled: { } vertexCode }
                && pixel is { State: GpuState.Ready, Compiled: { } pixelCode }
            )
            {
                StartBuild(key, ref kept, vertexCode, pixelCode);
            }
        }
    }

    // Builds a draw pipeline on a worker, and keeps it on the render thread. A rebuild leaves the pipeline before it in
    // use when it fails.
    private async Task BuildDrawAsync(
        (DrawShaders Shaders, ulong Colors, GpuFormat Depth) key,
        CompiledShader vertex,
        CompiledShader pixel,
        GpuFormat[] colorFormats,
        bool isRebuild
    )
    {
        CancellationToken stopping = _stopping.Token;
        _builds.AddCount();
        Result<VulkanPipeline> created;
        try
        {
            // The task takes no token: a task that is canceled before it starts would never count itself as ended.
            created = await Task.Run(() =>
                {
                    try
                    {
                        stopping.ThrowIfCancellationRequested();

                        return _pipelines.Create(vertex, pixel, key.Shaders, colorFormats, key.Depth);
                    }
                    finally
                    {
                        _builds.Signal();
                    }
                })
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            created = Result.Failure($"the pipeline build threw: {ex}");
        }

        await _threads.Enter(EngineThread.Render);
        if (stopping.IsCancellationRequested)
            return;

        VulkanShader pixelShader = GetOrStart(key.Shaders.Pixel);
        ref Asked kept = ref CollectionsMarshal.GetValueRefOrNullRef(_drawPipelines, key);
        if (!isRebuild)
        {
            pixelShader.BuildingPipelineCount--;
            if (!Unsafe.IsNullRef(ref kept))
                kept.IsBuilding = false;
        }

        // A build from a shader that compiled again since is dropped: the newer build can have ended before it. The
        // compile made the pipeline stale, so it is built again.
        if (GetOrStart(key.Shaders.Vertex).Compiled != vertex || pixelShader.Compiled != pixel)
        {
            if (created.Ok)
                _destroy(created.Value);

            return;
        }

        if (!Unsafe.IsNullRef(ref kept) && kept.IsRebuilding)
        {
            kept.IsRebuilding = false;
            pixelShader.RebuildingPipelineCount--;
        }

        if (!created.Ok && isRebuild)
        {
            _log.Error(
                $"The pipeline of {key.Shaders.Pixel.Name} did not build again, so the one before stays in use: {created.Error}"
            );

            return;
        }

        // A gem asks its shaders' state, not its pipeline's: the pixel shader is failed, so the gem tells the graph.
        if (!created.Ok)
        {
            _log.Error($"The passes that draw with {key.Shaders.Pixel.Name} are left out: {created.Error}");
            pixelShader.FailedVertices.Add(key.Shaders.Vertex);

            return;
        }

        if (Unsafe.IsNullRef(ref kept))
        {
            // No pass asked for it in the time that it took.
            _destroy(created.Value);

            return;
        }

        if (kept.Pipeline is { } before)
            _destroy(before);

        kept.Pipeline = created.Value;
    }

    // Waits until no build uses the device or adds a pipeline, as the owner frees both next. A wait at a boundary: the
    // render thread has ended, and a build needs no engine thread. The rest of BuildDrawAsync needs the render thread,
    // so this does not wait for it.
    private void WaitForBuilds()
    {
        _builds.Signal();
        _builds.Wait();
    }

    private GpuFormat[] GetFormats(in GpuRenderTargets targets)
    {
        GpuFormat[] formats = new GpuFormat[targets.ColorCount];
        for (int i = 0; i < formats.Length; i++)
        {
            formats[i] = _getFormat(targets.GetColorTarget(i).Texture);
        }

        return formats;
    }

    private VulkanShader GetOrStart(in ShaderEntry entry)
    {
        if (_shaders.TryGetValue(entry, out VulkanShader? shader))
            return shader;

        shader = new VulkanShader();
        _shaders.Add(entry, shader);
        CompileAsync(entry, shader).FireAndForget(_log);

        return shader;
    }

    private async Task CompileAsync(ShaderEntry entry, VulkanShader shader)
    {
        CancellationToken stopping = _stopping.Token;
        int compile = shader.CompileCount;

        // On a worker from the start: a compile runs inline up to its first wait, and its first ask is on the render
        // thread.
        Result<CompiledShader> compiled;
        try
        {
            compiled = await Task.Run(() => _compiler.CompileAsync(entry, stopping), stopping).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            compiled = Result.Failure($"{entry.Name} did not compile: the compiler threw: {ex}");
        }

        await _threads.Enter(EngineThread.Render);
        if (stopping.IsCancellationRequested)
            return;

        // A compile that a newer one replaced is dropped: it read the files before they changed.
        if (compile != shader.CompileCount)
            return;

        bool isAgain = shader.State == GpuState.Reloading;
        Result built = compiled.Ok ? Build(entry, compiled.Value, shader) : Result.Failure(compiled.Error);
        if (!built.Ok)
        {
            _log.Error(
                shader.IsUsable
                    ? $"{entry.Name} did not compile again, so what compiled before stays in use: {built.Error}"
                    : $"The passes that run {entry.Name} are left out: {built.Error}"
            );
            shader.State = isAgain ? GpuState.Ready : GpuState.Failed;
            BuildStale();

            return;
        }

        // The pipelines that did not build with the shader before can build now.
        shader.FailedVertices.Clear();
        foreach (VulkanShader pixel in _shaders.Values)
        {
            pixel.FailedVertices.Remove(entry);
        }

        // A draw pipeline built from the shader before is built again, and draws until the new one is there.
        foreach ((DrawShaders Shaders, ulong Colors, GpuFormat Depth) key in _drawPipelines.Keys)
        {
            if (key.Shaders.Vertex != entry && key.Shaders.Pixel != entry)
                continue;

            ref Asked kept = ref CollectionsMarshal.GetValueRefOrNullRef(_drawPipelines, key);
            kept.IsStale = true;
            if (kept.Pipeline is null || kept.IsRebuilding)
                continue;

            kept.IsRebuilding = true;
            GetOrStart(key.Shaders.Pixel).RebuildingPipelineCount++;
        }

        BuildStale();
    }

    // Keeps the compiled shader, and builds the pipeline of a compute shader.
    private Result Build(in ShaderEntry entry, CompiledShader compiled, VulkanShader shader)
    {
        if (entry.Stage != ShaderStage.Compute)
        {
            shader.Compiled = compiled;
            shader.State = GpuState.Ready;

            return Result.Success();
        }

        if (compiled.GroupSize.X == 0)
            return Result.Failure("it reported no group size.");

        Result<VulkanPipeline> pipeline = _pipelines.Create(compiled, entry.Name);
        if (!pipeline.Ok)
            return Result.Failure(pipeline.Error);

        if (shader.Pipeline is { } before)
            _destroy(before);

        shader.Pipeline = pipeline.Value;
        shader.GroupSize = compiled.GroupSize;
        shader.State = GpuState.Ready;

        return Result.Success();
    }

    // A draw pipeline, the end of the last frame that asked for it as a timestamp, the formats of its color targets,
    // whether a shader of it compiled again since its last build started, whether it draws with older code than that
    // of its shaders, until it is built again, whether its first build runs, whether this frame asked for it, and the
    // count of frames since then that did not.
    private record struct Asked(
        VulkanPipeline? Pipeline,
        long Timestamp,
        GpuFormat[] ColorFormats,
        bool IsStale,
        bool IsRebuilding,
        bool IsBuilding,
        bool IsAsked,
        int UnusedFrameCount
    );
}
