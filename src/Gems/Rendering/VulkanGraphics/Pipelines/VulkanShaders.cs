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

            return kept.Pipeline;
        }

        Span<GpuFormat> formats = stackalloc GpuFormat[targets.ColorCount];
        for (int i = 0; i < formats.Length; i++)
        {
            formats[i] = GetFormat(targets.ColorAt(i));
        }

        GetOrStart(shaders.Pixel).BuildingPipelines++;
        _drawPipelines[(shaders, colors, depth)] = new Asked(null, _frameTimestamp);
        BuildDrawAsync((shaders, colors, depth), vertex, pixel, formats.ToArray(), depth).FireAndForget();

        return null;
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

            _pipelines.Remove(removed);
            _frames.Current.Trash.Add(new(0, removed));
            destroyed++;
        }

        if (destroyed > 0)
            Log.Info($"Destroyed {destroyed} pipelines unasked for {UnusedSec} s; {_pipelines.Count} live.");
    }

    // Builds a draw pipeline on a worker, and keeps it on the render thread.
    private async Task BuildDrawAsync(
        (DrawShaders Shaders, ulong Colors, GpuFormat Depth) key,
        CompiledShader vertex,
        CompiledShader pixel,
        GpuFormat[] colorFormats,
        GpuFormat depth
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
        pixelShader.BuildingPipelines--;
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
                _pipelines.Remove(made.Value);
                _frames.Current.Trash.Add(new(0, made.Value));
            }

            return;
        }

        kept = kept with { Pipeline = made.Ok ? made.Value : null };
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

        Result built = compiled.Ok ? Build(entry, compiled.Value, shader) : Result.Failure(compiled.Error);
        if (built.Ok)
            return;

        Log.Error($"The passes that run {entry.Name} are left out: {built.Error}");
        shader.State = GpuState.Failed;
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
    private record struct Asked(VulkanPipeline? Pipeline, long Timestamp);
}
