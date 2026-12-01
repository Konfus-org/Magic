using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics;
using Magic.Threading;
using Magic.Utils;

namespace Magic.VulkanGraphics;

/// <summary>
/// A shader as the provider holds it: where its build is, and for a compute shader, its pipeline and group size.
/// </summary>
internal sealed class VulkanShader
{
    public GpuState State { get; set; }

    /// <summary>
    /// A vertex or pixel shader's compiled code, which draw pipelines are built from.
    /// </summary>
    public CompiledShader? Compiled { get; set; }

    public GpuPipeline Pipeline { get; set; }

    public (uint X, uint Y, uint Z) GroupSize { get; set; }
}

/// <summary>
/// Compiles the shaders that the graph's passes name, and builds their compute and draw pipelines on the first ask.
/// </summary>
/// <remarks>
/// Each shader compiles for Vulkan on its first ask, and a compute shader is then built into its pipeline. Each draw
/// pipeline is built on its first draw, with its shaders and its target formats. A draw or bound shader's pipeline
/// that no pass asks for in <see cref="UnusedFrames"/> frames is destroyed. Call it only on the render thread. The
/// compiles run on a worker.
/// </remarks>
internal sealed class VulkanShaders : Disposable
{
    /// <summary>
    /// How many frames in a row a draw or bound shader's pipeline may go unasked for before it is destroyed: about ten
    /// seconds at 60 frames a second, so a pass that pauses does not build its pipeline again.
    /// </summary>
    private const int UnusedFrames = 600;

    private readonly IShaderCompiler _compiler;

    private readonly VulkanResources _resources;

    private readonly VulkanFrames _frames;

    private readonly Threads _threads;

    private readonly Dictionary<ShaderEntry, VulkanShader> _shaders = [];

    /// <summary>
    /// The draw pipelines, by their shaders and the formats of the targets they draw into, a colour target's a byte
    /// each; none for one that did not build.
    /// </summary>
    private readonly Dictionary<(DrawShaders Shaders, ulong Colors, GpuFormat Depth), Asked> _drawPipelines = [];

    /// <summary>
    /// The bound shaders' pipelines, by their SPIR-V; none for one that failed.
    /// </summary>
    private readonly Dictionary<ReadOnlyMemory<byte>, Asked> _boundPipelines = [];

    /// <summary>
    /// Ends the compiles still running when the provider goes, so nothing is built for a device that is gone.
    /// </summary>
    private readonly CancellationTokenSource _stopping = new();

    public VulkanShaders(IShaderCompiler compiler, VulkanResources resources, VulkanFrames frames, Threads threads)
    {
        _compiler = compiler;
        _resources = resources;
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
    /// Gets the pipeline of <paramref name="shader"/>, built on the first ask; none after a failed build.
    /// </summary>
    public GpuPipeline Get(in BoundShader shader)
    {
        if (TryAsk(_boundPipelines, shader.Spirv) is { } kept)
            return kept;

        Result<GpuPipeline> made = _resources.CreatePipeline(shader);
        if (!made.Ok)
            Log.Error($"The passes that run {shader.EntryPoint} are left out: {made.Error}");

        GpuPipeline pipeline = made.Ok ? made.Value : GpuPipeline.None;
        _boundPipelines[shader.Spirv] = new Asked(pipeline, _frames.Current.Serial);

        return pipeline;
    }

    /// <summary>
    /// Gets the pipeline that <paramref name="shaders"/> draw into <paramref name="targets"/> with, and builds it on
    /// the first ask after both shaders are compiled.
    /// </summary>
    /// <remarks>
    /// It gives none until then, and after a failed build. A failed build also fails the pixel shader.
    /// </remarks>
    public GpuPipeline Get(in DrawShaders shaders, in GpuRenderTargets targets)
    {
        if (Get(shaders.Vertex)?.Compiled is not { } vertex || Get(shaders.Pixel)?.Compiled is not { } pixel)
            return GpuPipeline.None;

        ulong colors = 0;
        for (int i = 0; i < targets.Colors.Length; i++)
        {
            colors |= (ulong)GetFormat(targets.Colors[i]) << (8 * i);
        }

        GpuFormat depth = targets.Depth is { } target ? GetFormat(target) : GpuFormat.Unknown;
        if (TryAsk(_drawPipelines, (shaders, colors, depth)) is { } built)
            return built;

        ImmutableArray<GpuFormat>.Builder formats = ImmutableArray.CreateBuilder<GpuFormat>(targets.Colors.Length);
        foreach (GpuTarget color in targets.Colors)
        {
            formats.Add(GetFormat(color));
        }

        Result<GpuPipeline> made = _resources.CreatePipeline(
            new GraphicsPipelineDescription
            {
                VertexSpirv = vertex.Spirv,
                VertexEntryPoint = vertex.EntryPoint,
                PixelSpirv = pixel.Spirv,
                PixelEntryPoint = pixel.EntryPoint,
                ColorFormats = formats.MoveToImmutable(),
                DepthFormat = depth,
                Depth = shaders.Depth,
                Blend = shaders.Blend,
                Cull = shaders.Cull,
                DepthClamp = shaders.DepthClamp,
                Name = shaders.Pixel.Name,
            }
        );
        // A gem asks its shaders' state, not its pipeline's: the pixel shader is failed, so the gem tells the graph.
        if (!made.Ok)
        {
            Log.Error($"The passes that draw with {shaders.Pixel.Name} are left out: {made.Error}");
            GetOrStart(shaders.Pixel).State = GpuState.Failed;
        }

        GpuPipeline pipeline = made.Ok ? made.Value : GpuPipeline.None;
        _drawPipelines[(shaders, colors, depth)] = new Asked(pipeline, _frames.Current.Serial);

        return pipeline;
    }

    /// <summary>
    /// Destroys each draw and bound shader's pipeline that no pass asked for in the last <see cref="UnusedFrames"/>
    /// frames, after the frames in flight are done with it.
    /// </summary>
    public void DestroyUnasked()
    {
        int destroyed = DestroyUnasked(_drawPipelines) + DestroyUnasked(_boundPipelines);
        if (destroyed > 0)
        {
            int live = _resources.Pipelines.Items.Count();
            Log.Info($"Destroyed {destroyed} pipelines unasked for {UnusedFrames} frames; {live} live.");
        }
    }

    private int DestroyUnasked<TKey>(Dictionary<TKey, Asked> pipelines)
        where TKey : notnull
    {
        int destroyed = 0;
        ulong frame = _frames.Current.Serial;
        foreach ((TKey key, Asked entry) in pipelines)
        {
            if (frame - entry.Frame < UnusedFrames)
                continue;

            pipelines.Remove(key);
            if (_resources.Pipelines.Remove(entry.Pipeline.Id) is not { } removed)
                continue;

            _frames.Current.Trash.Add(new(entry.Pipeline.Id, removed));
            destroyed++;
        }

        return destroyed;
    }

    /// <summary>
    /// Gets the pipeline kept under <paramref name="key"/> and marks it as asked for in this frame; null when none is.
    /// </summary>
    private GpuPipeline? TryAsk<TKey>(Dictionary<TKey, Asked> pipelines, TKey key)
        where TKey : notnull
    {
        ref Asked kept = ref CollectionsMarshal.GetValueRefOrNullRef(pipelines, key);
        if (Unsafe.IsNullRef(ref kept))
            return null;

        kept.Frame = _frames.Current.Serial;

        return kept.Pipeline;
    }

    private GpuFormat GetFormat(in GpuTarget target) =>
        _resources.Textures[target.Texture.Id]?.Description.Format ?? GpuFormat.Unknown;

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

    /// <summary>
    /// Puts <paramref name="compiled"/> in <paramref name="shader"/>, with a compute shader's pipeline and group size.
    /// </summary>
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

        Result<GpuPipeline> pipeline = _resources.CreatePipeline(
            new ComputePipelineDescription
            {
                Spirv = compiled.Spirv,
                EntryPoint = compiled.EntryPoint,
                Name = entry.Name,
            }
        );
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
    private record struct Asked(GpuPipeline Pipeline, ulong Frame);
}
