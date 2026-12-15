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
/// for in <see cref="UnusedFrames"/> frames is destroyed. Call it only on the render thread. The
/// compiles run on a worker.
/// </remarks>
internal sealed class VulkanShaders : Disposable
{
    // About ten seconds at 60 frames a second, so a pass that pauses does not build its pipeline again.
    private const int UnusedFrames = 600;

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

    public GpuState GetState(in ShaderEntry entry) => GetOrStart(entry).State;

    /// <summary>
    /// Gets the shader after it is built; null while it compiles or after it failed.
    /// </summary>
    public VulkanShader? Get(in ShaderEntry entry) =>
        GetOrStart(entry) is { State: GpuState.Ready } shader ? shader : null;

    /// <summary>
    /// Gets the pipeline that <paramref name="shaders"/> draw into <paramref name="targets"/> with, and builds it on
    /// the first ask after both shaders are compiled.
    /// </summary>
    /// <remarks>
    /// It gives none until then, and after a failed build. A failed build also fails the pixel shader.
    /// </remarks>
    public VulkanPipeline? Get(in DrawShaders shaders, in GpuRenderTargets targets)
    {
        if (Get(shaders.Vertex)?.Compiled is not { } vertex || Get(shaders.Pixel)?.Compiled is not { } pixel)
            return null;

        ulong colors = 0;
        for (int i = 0; i < targets.Colors.Length; i++)
        {
            colors |= (ulong)GetFormat(targets.Colors[i]) << (8 * i);
        }

        GpuFormat depth = targets.Depth is { } target ? GetFormat(target) : GpuFormat.Unknown;
        ref Asked kept = ref CollectionsMarshal.GetValueRefOrNullRef(_drawPipelines, (shaders, colors, depth));
        if (!Unsafe.IsNullRef(ref kept))
        {
            kept.Frame = _frames.Current.Serial;

            return kept.Pipeline;
        }

        Span<GpuFormat> formats = stackalloc GpuFormat[targets.Colors.Length];
        for (int i = 0; i < formats.Length; i++)
        {
            formats[i] = GetFormat(targets.Colors[i]);
        }

        Result<VulkanPipeline> made = _pipelines.Create(vertex, pixel, shaders, formats, depth);
        // A gem asks its shaders' state, not its pipeline's: the pixel shader is failed, so the gem tells the graph.
        if (!made.Ok)
        {
            Log.Error($"The passes that draw with {shaders.Pixel.Name} are left out: {made.Error}");
            GetOrStart(shaders.Pixel).State = GpuState.Failed;
        }

        VulkanPipeline? pipeline = made.Ok ? made.Value : null;
        _drawPipelines[(shaders, colors, depth)] = new Asked(pipeline, _frames.Current.Serial);

        return pipeline;
    }

    /// <summary>
    /// Destroys each draw pipeline that no pass asked for in the last <see cref="UnusedFrames"/> frames, after the
    /// frames in flight are done with it.
    /// </summary>
    public void DestroyUnasked()
    {
        int destroyed = 0;
        ulong frame = _frames.Current.Serial;
        foreach (((DrawShaders, ulong, GpuFormat) key, Asked entry) in _drawPipelines)
        {
            if (frame - entry.Frame < UnusedFrames)
                continue;

            _drawPipelines.Remove(key);
            if (entry.Pipeline is not { } removed)
                continue;

            _pipelines.Remove(removed);
            _frames.Current.Trash.Add(new(0, removed));
            destroyed++;
        }

        if (destroyed > 0)
            Log.Info($"Destroyed {destroyed} pipelines unasked for {UnusedFrames} frames; {_pipelines.Count} live.");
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
    /// A pipeline, and the frame that last asked for it.
    /// </summary>
    private record struct Asked(VulkanPipeline? Pipeline, ulong Frame);
}
