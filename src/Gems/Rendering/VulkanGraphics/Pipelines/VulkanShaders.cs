using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Threading;
using Magic.Utils;
using Magic.VulkanGraphics.Frames;
using Magic.VulkanGraphics.Heap;

namespace Magic.VulkanGraphics.Pipelines;

/// <summary>
/// Compiles the shaders that the graph's passes name, and builds their compute and draw pipelines on the first ask.
/// </summary>
/// <remarks>
/// Each shader compiles for Vulkan on its first ask, and a compute shader is then built into its pipeline. Each draw
/// pipeline is built on its first draw, with its shaders and its target formats. A draw pipeline that no pass asks
/// for in <see cref="UnusedSec"/> seconds is destroyed. Call it only on the render thread. The
/// compiles run on a worker.
/// </remarks>
internal sealed class VulkanShaders : Disposable
{
    // Seconds, not frames, so that a pass that pauses for a while does not build its pipeline again at any frame rate.
    private const double UnusedSec = 10;

    private readonly IShaderCompiler _compiler;

    private readonly VulkanPipelines _pipelines;

    private readonly VulkanTextures _textures;

    private readonly VulkanFrames _frames;

    private readonly Threads _threads;

    private readonly Dictionary<ShaderEntry, VulkanShader> _shaders = [];

    // The compiles that ReloadShaders started, which take the place of the shader of their entry as they land.
    private readonly Dictionary<ShaderEntry, VulkanShader> _reloading = [];

    // By shaders and target formats, one byte for each colour target. None for a pipeline that did not build.
    private readonly Dictionary<(DrawShaders Shaders, ulong Colors, GpuFormat Depth), Asked> _drawPipelines = [];

    // Ends the running compiles when the provider goes, so nothing is built for a device that is gone.
    private readonly CancellationTokenSource _stopping = new();

    // When the last frame ended, in Stopwatch ticks: the time of each ask in the frame after it.
    private long _frameTimestamp = Stopwatch.GetTimestamp();

    public VulkanShaders(
        IShaderCompiler compiler,
        VulkanPipelines pipelines,
        VulkanTextures textures,
        VulkanFrames frames,
        Threads threads
    )
    {
        _compiler = compiler;
        _pipelines = pipelines;
        _textures = textures;
        _frames = frames;
        _threads = threads;

        // Tracked items run last first, so the cancel comes before the dispose.
        Track(_stopping);
        Track(_stopping.Cancel);
    }

    /// <summary>
    /// The state of the shader: loading too while a pipeline that draws with it is built on a worker, so that a gem
    /// leaves its passes out for the frames that it takes.
    /// </summary>
    public GpuState GetState(in ShaderEntry entry)
    {
        VulkanShader shader = GetOrStart(entry);

        return shader.State == GpuState.Ready && shader.BuildingPipelines > 0 ? GpuState.Loading : shader.State;
    }

    /// <summary>
    /// Gets the shader after it is built; null while it compiles or after it failed.
    /// </summary>
    public VulkanShader? Get(in ShaderEntry entry) =>
        GetOrStart(entry) is { State: GpuState.Ready } shader ? shader : null;

    /// <summary>
    /// Gets the pipeline that <paramref name="shaders"/> draw into <paramref name="targets"/> with, and starts to build
    /// it on a worker at the first ask after both shaders are compiled.
    /// </summary>
    /// <remarks>
    /// It gives none until the build ends, and after a failed build. A failed build also fails the pixel shader.
    /// </remarks>
    public VulkanPipeline? Get(in DrawShaders shaders, in GpuRenderTargets targets)
    {
        if (Get(shaders.Vertex)?.Compiled is not { } vertex || Get(shaders.Pixel)?.Compiled is not { } pixel)
            return null;

        ulong colors = 0;
        for (int i = 0; i < targets.ColorCount; i++)
        {
            colors |= (ulong)GetFormat(targets.ColorAt(i)) << (8 * i);
        }

        GpuFormat depth = targets.Depth is { } target ? GetFormat(target) : GpuFormat.Unknown;
        ref Asked kept = ref CollectionsMarshal.GetValueRefOrNullRef(_drawPipelines, (shaders, colors, depth));
        if (!Unsafe.IsNullRef(ref kept))
        {
            kept.Timestamp = _frameTimestamp;
            if (!kept.IsStale)
                return kept.Pipeline;

            // A shader of the pipeline compiled again: the pipeline is built again, and the old one draws meanwhile.
            kept.IsStale = false;
            BuildDrawAsync((shaders, colors, depth), vertex, pixel, GetFormats(targets), depth, true).FireAndForget();

            return kept.Pipeline;
        }

        GetOrStart(shaders.Pixel).BuildingPipelines++;
        _drawPipelines[(shaders, colors, depth)] = new Asked(null, _frameTimestamp, false);
        BuildDrawAsync((shaders, colors, depth), vertex, pixel, GetFormats(targets), depth, false).FireAndForget();

        return null;
    }

    /// <summary>
    /// Compiles each shader again, as a shader file changed. Each keeps its place until its new build lands, then the
    /// draw pipelines built from it are built again.
    /// </summary>
    public void Reload()
    {
        foreach (ShaderEntry entry in _shaders.Keys)
        {
            VulkanShader next = new();
            _reloading[entry] = next;
            CompileAsync(entry, next).FireAndForget();
        }
    }

    /// <summary>
    /// Destroys each draw pipeline that no pass asked for in the last <see cref="UnusedSec"/> seconds, after the
    /// frames in flight are done with it. Call it one time a frame, after the frame's asks.
    /// </summary>
    public void DestroyUnasked()
    {
        int destroyed = 0;
        _frameTimestamp = Stopwatch.GetTimestamp();
        long unused = (long)(UnusedSec * Stopwatch.Frequency);
        foreach (((DrawShaders, ulong, GpuFormat) key, Asked entry) in _drawPipelines)
        {
            if (_frameTimestamp - entry.Timestamp < unused)
                continue;

            _drawPipelines.Remove(key);
            if (entry.Pipeline is not { } removed)
                continue;

            Trash(removed);
            destroyed++;
        }

        if (destroyed > 0)
            Log.Info($"Destroyed {destroyed} pipelines unasked for {UnusedSec} s; {_pipelines.Count} live.");
    }

    // Builds a draw pipeline on a worker, and keeps it on the render thread. A rebuild leaves the pipeline before it in
    // use when it fails.
    private async Task BuildDrawAsync(
        (DrawShaders Shaders, ulong Colors, GpuFormat Depth) key,
        CompiledShader vertex,
        CompiledShader pixel,
        GpuFormat[] colorFormats,
        GpuFormat depth,
        bool isRebuild
    )
    {
        CancellationToken stopping = _stopping.Token;
        Result<VulkanPipeline> made;
        try
        {
            made = await Task.Run(() => _pipelines.Create(vertex, pixel, key.Shaders, colorFormats, depth), stopping)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            made = Result.Failure($"the pipeline build threw: {ex}");
        }

        await _threads.Enter(EngineThread.Render);
        if (stopping.IsCancellationRequested)
            return;

        VulkanShader pixelShader = GetOrStart(key.Shaders.Pixel);
        if (!isRebuild)
            pixelShader.BuildingPipelines--;

        if (!made.Ok && isRebuild)
        {
            Log.Error(
                $"The pipeline of {key.Shaders.Pixel.Name} did not build again, so the one before stays in use: {made.Error}"
            );

            return;
        }

        // A gem asks its shaders' state, not its pipeline's: the pixel shader is failed, so the gem tells the graph.
        if (!made.Ok)
        {
            Log.Error($"The passes that draw with {key.Shaders.Pixel.Name} are left out: {made.Error}");
            pixelShader.State = GpuState.Failed;
        }

        ref Asked kept = ref CollectionsMarshal.GetValueRefOrNullRef(_drawPipelines, key);
        if (Unsafe.IsNullRef(ref kept))
        {
            // No pass asked for it in the time that it took.
            if (made.Ok)
            {
                Trash(made.Value);
            }

            return;
        }

        if (made.Ok && kept.Pipeline is { } before)
            Trash(before);

        kept = kept with { Pipeline = made.Ok ? made.Value : null };
    }

    private GpuFormat[] GetFormats(in GpuRenderTargets targets)
    {
        GpuFormat[] formats = new GpuFormat[targets.ColorCount];
        for (int i = 0; i < formats.Length; i++)
        {
            formats[i] = GetFormat(targets.ColorAt(i));
        }

        return formats;
    }

    private GpuFormat GetFormat(in GpuTarget target) =>
        _textures[target.Texture.Id]?.Description.Format ?? GpuFormat.Unknown;

    private VulkanShader GetOrStart(in ShaderEntry entry)
    {
        if (_shaders.TryGetValue(entry, out VulkanShader? shader))
            return shader;

        shader = new VulkanShader();
        _shaders.Add(entry, shader);
        CompileAsync(entry, shader).FireAndForget();

        return shader;
    }

    private async Task CompileAsync(ShaderEntry entry, VulkanShader shader)
    {
        CancellationToken stopping = _stopping.Token;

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
        bool isCurrent = _shaders.TryGetValue(entry, out VulkanShader? current) && current == shader;
        bool isNext = _reloading.TryGetValue(entry, out VulkanShader? next) && next == shader;
        if (!isCurrent && !isNext)
            return;

        Result built = compiled.Ok ? Build(entry, compiled.Value, shader) : Result.Failure(compiled.Error);
        if (isNext && current is not null)
        {
            _reloading.Remove(entry);
            Replace(entry, current, shader, built);

            return;
        }

        if (built.Ok)
            return;

        Log.Error($"The passes that run {entry.Name} are left out: {built.Error}");
        shader.State = GpuState.Failed;
    }

    // Puts the shader that compiled again in the place of the one before, and marks the draw pipelines built from it to
    // build again. A shader that fails to compile again leaves the one before in use.
    private void Replace(in ShaderEntry entry, VulkanShader before, VulkanShader next, Result built)
    {
        if (!built.Ok)
        {
            Log.Error($"{entry.Name} did not compile again, so what compiled before stays in use: {built.Error}");

            return;
        }

        next.BuildingPipelines = before.BuildingPipelines;
        _shaders[entry] = next;
        if (before.Pipeline is { } pipeline)
            Trash(pipeline);

        foreach ((DrawShaders Shaders, ulong Colors, GpuFormat Depth) key in _drawPipelines.Keys)
        {
            if (key.Shaders.Vertex == entry || key.Shaders.Pixel == entry)
                CollectionsMarshal.GetValueRefOrNullRef(_drawPipelines, key).IsStale = true;
        }
    }

    // Destroys a pipeline once the frames that use it are done.
    private void Trash(VulkanPipeline pipeline)
    {
        _pipelines.Remove(pipeline);
        _frames.Current.Trash.Add(new(0, pipeline));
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

        if (compiled.GroupSizeX == 0)
            return Result.Failure("it reported no group size.");

        Result<VulkanPipeline> pipeline = _pipelines.Create(compiled, entry.Name);
        if (!pipeline.Ok)
            return Result.Failure(pipeline.Error);

        shader.Pipeline = pipeline.Value;
        shader.GroupSize = (compiled.GroupSizeX, compiled.GroupSizeY, compiled.GroupSizeZ);
        shader.State = GpuState.Ready;

        return Result.Success();
    }

    /// <summary>
    /// A pipeline, and when a frame last asked for it, in <see cref="Stopwatch"/> ticks.
    /// </summary>
    // A draw pipeline, the time of the last ask for it, and whether a shader of it compiled again since it was built.
    private record struct Asked(VulkanPipeline? Pipeline, long Timestamp, bool IsStale);
}
