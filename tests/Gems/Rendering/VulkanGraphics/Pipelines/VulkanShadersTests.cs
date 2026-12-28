using System.Collections.Concurrent;
using System.Linq;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Testing;
using Magic.Threading;
using Magic.Utils;
using Magic.VulkanGraphics.Pipelines;
using Vortice.Vulkan;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.VulkanGraphics.Tests.Pipelines;

/// <summary>
/// The shaders of the passes and the pipelines built from them, as their files change.
/// </summary>
/// <remarks>
/// A compile and a build run on a worker, so a test waits for what they give. No test needs a GPU: a pipeline is only
/// the compiled shaders that it was built from.
/// </remarks>
public sealed class VulkanShadersTests
{
    private const ulong VertexModule = 1;

    private const ulong PixelModule = 2;

    private const ulong OtherModule = 3;

    [Fact]
    public void AComputeShaderThatDoesNotCompileAgainKeepsItsPipeline()
    {
        using Bench bench = new();
        ShaderEntry fill = CreateEntry("Fill", PixelModule, ShaderStage.Compute);
        bench.Compile(fill);
        VulkanPipeline? before = bench.Shaders.Get(fill)?.Pipeline;
        bench.BreakCompile(fill);

        bench.Shaders.Reload(PixelModule);
        bench.Run.UpdateUntil(() => bench.Shaders.GetState(fill) != GpuState.Reloading);

        Assert.Equal((GpuState.Ready, before), (bench.Shaders.GetState(fill), bench.Shaders.Get(fill)?.Pipeline));
    }

    [Fact]
    public void ADrawKeepsItsPipelineWhenItsShaderDoesNotCompileAgain()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        VulkanPipeline before = bench.BuildFirst(draw);
        bench.BreakCompile(draw.Pixel);

        bench.Shaders.Reload(PixelModule);
        bench.Run.UpdateUntil(() => bench.Shaders.GetState(draw.Pixel) != GpuState.Reloading);

        Assert.Same(before, bench.Get(draw));
    }

    [Fact]
    public void ADrawKeepsItsPipelineWhenTheNewOneDoesNotBuild()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        VulkanPipeline before = bench.BuildFirst(draw);

        bench.Edit(draw.Pixel, bench.Pipelines.Refuse);
        bench.Get(draw);
        bench.Run.UpdateUntil(() => bench.Run.Logged.Errors.Count == 1);

        Assert.Equal((GpuState.Ready, before), (bench.Shaders.GetState(draw.Pixel), bench.Get(draw)));
    }

    [Fact]
    public void AShaderThatIsRepairedIsReadyAgain()
    {
        using Bench bench = new();
        ShaderEntry fill = CreateEntry("Fill", PixelModule, ShaderStage.Compute);
        bench.BreakCompile(fill);
        bench.Run.UpdateUntil(() => bench.Shaders.GetState(fill) == GpuState.Failed);
        bench.Give(fill);

        bench.Shaders.Reload(PixelModule);
        bench.Run.UpdateUntil(() => bench.Shaders.GetState(fill) == GpuState.Ready);

        Assert.Equal(GpuState.Ready, bench.Shaders.GetState(fill));
    }

    [Fact]
    public void ARepairedPixelShaderBuildsItsFailedPipeline()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        bench.BuildRefused(draw, draw.Pixel);
        CompiledShader repaired = bench.Edit(draw.Pixel);

        bench.Run.UpdateUntil(() => bench.Get(draw) is not null);

        Assert.Same(repaired, bench.Pipelines.GetShader(bench.Get(draw)));
    }

    [Fact]
    public void AChangedModuleCompilesOnlyTheShadersThatUseIt()
    {
        using Bench bench = new();
        ShaderEntry itself = CreateEntry("Itself", PixelModule, ShaderStage.Pixel);
        ShaderEntry argument = CreateEntry("Argument", VertexModule, ShaderStage.Pixel) with
        {
            TypeArguments = [new ShaderTypeArgument(new AssetHandle<Shader>(PixelModule), "Paint")],
        };
        ShaderEntry other = CreateEntry("Other", OtherModule, ShaderStage.Pixel);
        bench.Compile(itself);
        bench.Compile(argument);
        bench.Compile(other);
        bench.HoldCompiles(itself, argument, other);

        bench.Shaders.Reload(PixelModule);

        Assert.Equal(
            (GpuState.Reloading, GpuState.Reloading, GpuState.Ready),
            (bench.Shaders.GetState(itself), bench.Shaders.GetState(argument), bench.Shaders.GetState(other))
        );
    }

    [Fact]
    public void AChangedModuleLeavesThePipelinesOfTheOtherShaders()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        DrawShaders other = draw with { Pixel = CreateEntry("Other", OtherModule, ShaderStage.Pixel) };
        VulkanPipeline drawBefore = bench.BuildFirst(draw);
        bench.BuildFirst(other);
        bench.Edit(draw.Pixel);

        bench.Run.UpdateUntil(() => bench.Get(other) is not null && bench.Get(draw) != drawBefore);

        Assert.Equal(
            [draw.Pixel.Name, other.Pixel.Name, draw.Pixel.Name],
            bench.Pipelines.Started.Select(static build => build.Name)
        );
    }

    [Fact]
    public void TheOldPipelineDrawsWhileTheNewOneIsBuilt()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        VulkanPipeline before = bench.BuildFirst(draw);
        bench.Edit(draw.Pixel, bench.Pipelines.Hold);

        VulkanPipeline? atTheAsk = bench.Get(draw);
        bench.Run.UpdateUntil(() => bench.Pipelines.Started.Count == 2);

        Assert.Equal((before, before), (atTheAsk, bench.Get(draw)));
    }

    [Fact]
    public void APipelineWhoseFirstBuildTakesLongIsInUseWhenItIsBuilt()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        bench.Compile(draw.Vertex);
        bench.Pipelines.Hold(bench.Compile(draw.Pixel));
        bench.Get(draw);
        bench.Run.UpdateUntil(() => bench.Pipelines.Started.Count == 1);

        // No pass asks for a pipeline while its shader is loading, so the time of the build is time with no ask.
        bench.LeaveUnused();
        bench.Pipelines.ReleaseAll();
        bench.Run.UpdateUntil(() => bench.Shaders.GetState(draw.Pixel) != GpuState.Loading);

        Assert.NotNull(bench.Get(draw));
    }

    [Fact]
    public void APipelineThatEachFrameAsksForStaysWhenTheFramesTakeLong()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        VulkanPipeline built = bench.BuildFirst(draw);
        bench.Shaders.DestroyUnused();

        bench.Get(draw);
        bench.Run.Time.Advance(TimeSpan.FromMinutes(1));
        bench.Shaders.DestroyUnused();

        Assert.Equal((built, 0), (bench.Get(draw), bench.Destroyed.Count));
    }

    [Fact]
    public void APipelineThatAFewLongFramesDoNotAskForStays()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        VulkanPipeline built = bench.BuildFirst(draw);
        bench.Shaders.DestroyUnused();

        bench.Run.Time.Advance(TimeSpan.FromMinutes(1));
        bench.Shaders.DestroyUnused();
        bench.Shaders.DestroyUnused();

        Assert.Equal((built, 0), (bench.Get(draw), bench.Destroyed.Count));
    }

    [Fact]
    public void APipelineThatNoFrameOfAMinuteAsksForIsDestroyed()
    {
        using Bench bench = new();
        VulkanPipeline built = bench.BuildFirst(CreateDraw());

        bench.LeaveUnused();

        Assert.Equal([built], bench.Destroyed);
    }

    [Fact]
    public void TheNewPipelineTakesThePlaceOfTheOldOne()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        VulkanPipeline before = bench.BuildFirst(draw);
        CompiledShader edited = bench.Edit(draw.Pixel);

        bench.Run.UpdateUntil(() => bench.Get(draw) != before);

        Assert.Same(edited, bench.Pipelines.GetShader(bench.Get(draw)));
    }

    [Fact]
    public void TheOldPipelineIsDestroyedWhenTheNewOneTakesItsPlace()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        VulkanPipeline before = bench.BuildFirst(draw);
        bench.Edit(draw.Pixel);

        bench.Run.UpdateUntil(() => bench.Get(draw) != before);

        Assert.Equal([before], bench.Destroyed);
    }

    [Fact]
    public void TheNewestOfTwoCompilesIsInUse()
    {
        using Bench bench = new();
        ShaderEntry fill = CreateEntry("Fill", PixelModule, ShaderStage.Compute);

        CompiledShader newest = bench.CompileTwice(fill);

        Assert.Same(newest, bench.Pipelines.GetShader(bench.Shaders.Get(fill)?.Pipeline));
    }

    [Fact]
    public void ACompileThatANewerOneReplacedBuildsNoPipeline()
    {
        using Bench bench = new();

        CompiledShader newest = bench.CompileTwice(CreateEntry("Fill", PixelModule, ShaderStage.Compute));

        Assert.Equal([newest], bench.Pipelines.Started.Select(static build => build.Pixel));
    }

    [Fact]
    public void AShaderWithNoPipelineFailsWhenItsPipelineDoesNotBuildAgain()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        bench.BuildRefused(draw, draw.Pixel);
        bench.Pipelines.Refuse(bench.Give(draw.Pixel));

        bench.Shaders.Reload(PixelModule);
        bench.Run.UpdateUntil(() => bench.Run.Logged.Errors.Count == 2);

        Assert.Equal(GpuState.Failed, bench.Shaders.GetState(draw.Pixel));
    }

    [Fact]
    public void AShaderWithNoPipelineIsLoadingWhileItsPipelineIsBuiltAgain()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        bench.BuildRefused(draw, draw.Pixel);

        bench.Edit(draw.Pixel, bench.Pipelines.Hold);
        bench.Get(draw);

        Assert.Equal(GpuState.Loading, bench.Shaders.GetState(draw.Pixel));
    }

    [Fact]
    public void ARepairedVertexShaderBuildsTheFailedPipelineAgain()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        bench.BuildRefused(draw, draw.Vertex);
        CompiledShader repaired = bench.Edit(draw.Vertex);

        bench.TryBuild(draw);

        Assert.Same(repaired, bench.Pipelines.GetVertexShader(bench.Get(draw)));
    }

    [Fact]
    public void ARepairedVertexShaderClearsTheFailureOfAPipelineThatIsGone()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        bench.BuildRefused(draw, draw.Vertex);
        bench.LeaveUnused();

        bench.Edit(draw.Vertex);

        Assert.Equal(GpuState.Ready, bench.Shaders.GetState(draw.Pixel));
    }

    [Fact]
    public void AnotherVertexShaderLeavesTheShaderOfAFailedPipelineFailed()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        ShaderEntry other = CreateEntry("Other", OtherModule, ShaderStage.Vertex);
        bench.Compile(other);
        bench.BuildRefused(draw, draw.Vertex);

        bench.Edit(other);

        Assert.Equal(GpuState.Failed, bench.Shaders.GetState(draw.Pixel));
    }

    [Fact]
    public void TheLastOfTwoQuickEditsDraws()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        VulkanPipeline before = bench.BuildFirst(draw);
        bench.Edit(draw.Pixel, bench.Pipelines.Hold);
        bench.Get(draw);
        CompiledShader last = bench.Edit(draw.Pixel);
        bench.Run.UpdateUntil(() => bench.Get(draw) != before);

        // The build of the first edit ends after that of the last one, and one of the two is destroyed.
        bench.Pipelines.ReleaseAll();
        bench.Run.UpdateUntil(() => bench.Destroyed.Count == 2);

        Assert.Same(last, bench.Pipelines.GetShader(bench.Get(draw)));
    }

    [Theory]
    [InlineData(ShaderStage.Vertex)]
    [InlineData(ShaderStage.Pixel)]
    public void AnOldBuildThatFailsLeavesTheRepairedShaderReady(ShaderStage repaired)
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        CompiledShader vertex = bench.Compile(draw.Vertex);
        CompiledShader pixel = bench.Compile(draw.Pixel);
        bench.Pipelines.Refuse(repaired == ShaderStage.Vertex ? vertex : pixel);
        bench.Pipelines.Hold(pixel);
        bench.Get(draw);
        bench.Edit(repaired == ShaderStage.Vertex ? draw.Vertex : draw.Pixel);

        bench.Pipelines.ReleaseAll();
        bench.Run.UpdateUntil(() => bench.Shaders.GetState(draw.Pixel) != GpuState.Loading);

        Assert.Equal(GpuState.Ready, bench.Shaders.GetState(draw.Pixel));
    }

    [Fact]
    public void AShaderIsReloadingUntilItsPipelineIsBuiltAgain()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        bench.BuildFirst(draw);

        bench.Edit(draw.Pixel, bench.Pipelines.Hold);

        Assert.Equal(GpuState.Reloading, bench.Shaders.GetState(draw.Pixel));
    }

    [Fact]
    public void AShaderIsReadyOnceItsNewPipelineDraws()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        bench.BuildFirst(draw);

        CompiledShader edited = bench.Edit(draw.Pixel);
        bench.Run.UpdateUntil(() => bench.Shaders.GetState(draw.Pixel) == GpuState.Ready);

        Assert.Same(edited, bench.Pipelines.GetShader(bench.Get(draw)));
    }

    [Fact]
    public void AShaderIsReloadingWhileThePipelineOfItsChangedVertexShaderIsBuiltAgain()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        CompiledShader pixel = bench.Compile(draw.Pixel);
        bench.BuildFirst(draw);
        bench.Pipelines.Hold(pixel);

        bench.Edit(draw.Vertex);

        Assert.Equal(GpuState.Reloading, bench.Shaders.GetState(draw.Pixel));
    }

    [Fact]
    public void AShaderWhosePipelineDoesNotBuildAgainIsReadyWithTheOldOne()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        VulkanPipeline before = bench.BuildFirst(draw);

        bench.Edit(draw.Pixel, bench.Pipelines.Refuse);
        bench.Run.UpdateUntil(() => bench.Shaders.GetState(draw.Pixel) == GpuState.Ready);

        Assert.Same(before, bench.Get(draw));
    }

    [Fact]
    public void AShaderWhosePipelineDoesNotBuildAgainIsLoggedOneTime()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        bench.BuildFirst(draw);

        bench.Edit(draw.Pixel, bench.Pipelines.Refuse);
        bench.Run.UpdateUntil(() => bench.Shaders.GetState(draw.Pixel) == GpuState.Ready);

        Assert.Contains(draw.Pixel.Name, Assert.Single(bench.Run.Logged.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void AShaderWhosePipelineGoesWhileItIsBuiltAgainIsReady()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDraw();
        bench.BuildFirst(draw);
        bench.Edit(draw.Pixel, bench.Pipelines.Hold);

        bench.LeaveUnused();

        Assert.Equal(GpuState.Ready, bench.Shaders.GetState(draw.Pixel));
    }

    [Fact]
    public void APipelineIsBuiltAgainOneTimeWhenBothItsShadersChange()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDrawOfOneFile();
        bench.BuildFirst(draw);
        CompiledShader vertex = bench.Give(draw.Vertex);
        TaskCompletionSource<Result<CompiledShader>> running = new();
        bench.Compiler.Compiles[draw.Pixel.Name] = running.Task;
        bench.Shaders.Reload(VertexModule);
        bench.Run.UpdateUntil(() => bench.Shaders.GetState(draw.Vertex) == GpuState.Ready);
        CompiledShader pixel = CreateCompiled(draw.Pixel);

        running.SetResult(Result.Success(pixel));
        bench.Run.UpdateUntil(() => bench.Shaders.GetState(draw.Pixel) == GpuState.Ready);

        Assert.Equal([new Build(draw.Pixel.Name, vertex, pixel)], bench.Pipelines.Started.Skip(1));
    }

    // A compile can end before the reload returns, when a worker is faster than the render thread. No fake can decide
    // that, so the test edits the file as often as it takes for this to happen many times.
    [Fact]
    public void EachPipelineIsBuiltFromTheTwoShadersOfOneEdit()
    {
        using Bench bench = new();
        DrawShaders draw = CreateDrawOfOneFile();
        bench.BuildFirst(draw);
        List<Build> edits = [];

        for (int edit = 0; edit < 2000; edit++)
        {
            edits.Add(new Build(draw.Pixel.Name, bench.Give(draw.Vertex), bench.Give(draw.Pixel)));
            bench.Shaders.Reload(VertexModule);
            bench.Run.UpdateUntil(() => bench.Shaders.GetState(draw.Pixel) == GpuState.Ready);
        }

        Assert.Equal(edits, bench.Pipelines.Started.Skip(1));
    }

    private static ShaderEntry CreateEntry(string name, ulong module, ShaderStage stage) =>
        new()
        {
            Module = new AssetHandle<Shader>(module),
            Name = name,
            Stage = stage,
        };

    private static DrawShaders CreateDraw() =>
        new(
            CreateEntry("Vertex", VertexModule, ShaderStage.Vertex),
            CreateEntry("Pixel", PixelModule, ShaderStage.Pixel)
        );

    // A draw whose two shaders are in one file, so that they change together.
    private static DrawShaders CreateDrawOfOneFile() =>
        new(
            CreateEntry("Vertex", VertexModule, ShaderStage.Vertex),
            CreateEntry("Pixel", VertexModule, ShaderStage.Pixel)
        );

    private static CompiledShader CreateCompiled(in ShaderEntry entry) =>
        new()
        {
            Spirv = default,
            EntryPoint = entry.Name,
            GroupSize = entry.Stage == ShaderStage.Compute ? (8u, 8u, 1u) : default,
        };

    /// <summary>
    /// The shaders of a provider with no GPU, on a run whose thread is the render thread too.
    /// </summary>
    private sealed class Bench : Disposable
    {
        private static readonly GpuRenderTargets _targets = new()
        {
            Color = new GpuTarget { Texture = new GpuTexture(1) },
        };

        public Bench()
        {
            Run = new TestRun();
            Track(Run);
            Shaders = new VulkanShaders(
                Compiler,
                Pipelines,
                static _ => GpuFormat.R8G8B8A8Unorm,
                Destroyed.Add,
                Run.Get<Threads>(),
                Run.Time,
                Run.Get<Log>()
            );
            Track(Shaders);

            // Before the shaders go, as they wait for the builds that still run.
            Track(Pipelines.ReleaseAll);
        }

        public TestRun Run { get; }

        public FakeShaderCompiler Compiler { get; } = new();

        public FakePipelines Pipelines { get; } = new();

        public VulkanShaders Shaders { get; }

        public List<VulkanPipeline> Destroyed { get; } = [];

        /// <summary>
        /// Gives the next compiles of the entry a new result, as an edit of its file does.
        /// </summary>
        public CompiledShader Give(in ShaderEntry entry)
        {
            CompiledShader compiled = CreateCompiled(entry);
            Compiler.Compiles[entry.Name] = Task.FromResult(Result.Success(compiled));

            return compiled;
        }

        public void BreakCompile(in ShaderEntry entry) =>
            Compiler.Compiles[entry.Name] = Task.FromResult<Result<CompiledShader>>(Result.Failure("A bad line."));

        /// <summary>
        /// Makes the next compiles of the entries run and never end.
        /// </summary>
        public void HoldCompiles(params ReadOnlySpan<ShaderEntry> entries)
        {
            foreach (ShaderEntry entry in entries)
            {
                Compiler.Compiles[entry.Name] = new TaskCompletionSource<Result<CompiledShader>>().Task;
            }
        }

        /// <summary>
        /// Compiles the entry for the first time.
        /// </summary>
        public CompiledShader Compile(ShaderEntry entry)
        {
            CompiledShader compiled = Give(entry);
            Run.UpdateUntil(() => Shaders.GetState(entry) == GpuState.Ready);

            return compiled;
        }

        /// <summary>
        /// Changes the file of a vertex or pixel shader that compiled, and waits until the new compile is in use.
        /// </summary>
        /// <param name="entry">The shader.</param>
        /// <param name="prepare">Gets the new compile before a pipeline is built from it.</param>
        public CompiledShader Edit(ShaderEntry entry, Action<CompiledShader>? prepare = null)
        {
            CompiledShader edited = Give(entry);
            prepare?.Invoke(edited);
            Shaders.Reload(entry.Module.Id);
            Run.UpdateUntil(() => Shaders.Get(entry)?.Compiled == edited);

            return edited;
        }

        /// <summary>
        /// Changes the file of the compute shader while its first compile runs, ends the compile of the change and then
        /// the first one, and gives the shader of the change.
        /// </summary>
        public CompiledShader CompileTwice(ShaderEntry compute)
        {
            TaskCompletionSource<Result<CompiledShader>> first = new();
            TaskCompletionSource<Result<CompiledShader>> second = new();
            Compiler.Compiles[compute.Name] = first.Task;
            Shaders.GetState(compute);
            Run.UpdateUntil(() => Compiler.Started.Count == 1);
            Compiler.Compiles[compute.Name] = second.Task;
            Shaders.Reload(compute.Module.Id);
            CompiledShader newest = CreateCompiled(compute);

            second.SetResult(Result.Success(newest));
            Run.UpdateUntil(() => Shaders.GetState(compute) == GpuState.Ready);
            first.SetResult(Result.Success(CreateCompiled(compute)));

            // A compile that is dropped leaves no trace. One that starts after it ended comes back after it.
            Compile(CreateEntry("Later", OtherModule, ShaderStage.Vertex));

            return newest;
        }

        public VulkanPipeline? Get(in DrawShaders draw) => Shaders.Get(draw, _targets);

        /// <summary>
        /// Ends the frame of the last asks, and then the frames of a minute with no ask.
        /// </summary>
        public void LeaveUnused()
        {
            Shaders.DestroyUnused();
            Run.Time.Advance(TimeSpan.FromMinutes(1));
            for (int i = 0; i < 200; i++)
            {
                Shaders.DestroyUnused();
            }
        }

        /// <summary>
        /// Asks for the pipeline of the draw, and waits until its build ends.
        /// </summary>
        public void TryBuild(DrawShaders draw)
        {
            Get(draw);
            Run.UpdateUntil(() => Shaders.GetState(draw.Pixel) != GpuState.Loading);
        }

        /// <summary>
        /// Compiles the shaders of the draw and builds its pipeline.
        /// </summary>
        public VulkanPipeline BuildFirst(DrawShaders draw)
        {
            Compile(draw.Vertex);
            Compile(draw.Pixel);
            TryBuild(draw);

            return Get(draw) ?? throw new InvalidOperationException($"{draw.Pixel.Name} has no pipeline.");
        }

        /// <summary>
        /// Compiles the shaders of the draw, and fails the first build of its pipeline because of the shader
        /// <paramref name="refused"/> of it.
        /// </summary>
        public void BuildRefused(DrawShaders draw, in ShaderEntry refused)
        {
            CompiledShader vertex = Compile(draw.Vertex);
            CompiledShader pixel = Compile(draw.Pixel);
            Pipelines.Refuse(refused == draw.Vertex ? vertex : pixel);
            TryBuild(draw);
        }
    }

    // The start of a build of a pipeline, by the name of its pixel or compute shader. A compute shader is both shaders.
    private sealed record Build(string Name, CompiledShader Vertex, CompiledShader Pixel);

    /// <summary>
    /// Pipelines that are only the shaders that they were built from. Any thread.
    /// </summary>
    private sealed class FakePipelines : IVulkanPipelines
    {
        private readonly ConcurrentDictionary<VulkanPipeline, Build> _built = [];

        private readonly ConcurrentDictionary<CompiledShader, ManualResetEventSlim> _held = [];

        // The shaders whose pipelines do not build. The values mean nothing.
        private readonly ConcurrentDictionary<CompiledShader, bool> _refused = [];

        /// <summary>
        /// Each build, in the order that the builds started.
        /// </summary>
        public ConcurrentQueue<Build> Started { get; } = [];

        public int Count => _built.Count;

        public Result<VulkanPipeline> Create(CompiledShader compute, string name) =>
            Run(new Build(name, compute, compute));

        public Result<VulkanPipeline> Create(
            CompiledShader vertex,
            CompiledShader pixel,
            in DrawShaders shaders,
            ReadOnlySpan<GpuFormat> colorFormats,
            GpuFormat depthFormat
        ) => Run(new Build(shaders.Pixel.Name, vertex, pixel));

        /// <summary>
        /// The pixel or compute shader that the pipeline was built from; null for no pipeline.
        /// </summary>
        public CompiledShader? GetShader(VulkanPipeline? pipeline) =>
            pipeline is null ? null : _built.GetValueOrDefault(pipeline)?.Pixel;

        /// <summary>
        /// The vertex shader that the pipeline was built from; null for no pipeline.
        /// </summary>
        public CompiledShader? GetVertexShader(VulkanPipeline? pipeline) =>
            pipeline is null ? null : _built.GetValueOrDefault(pipeline)?.Vertex;

        /// <summary>
        /// Makes each build with the shader <paramref name="refused"/> fail.
        /// </summary>
        public void Refuse(CompiledShader refused) => _refused.TryAdd(refused, true);

        /// <summary>
        /// Makes each build with the pixel shader <paramref name="pixel"/> run until <see cref="ReleaseAll"/>.
        /// </summary>
        public void Hold(CompiledShader pixel) => _held.TryAdd(pixel, new ManualResetEventSlim());

        public void ReleaseAll()
        {
            foreach (ManualResetEventSlim gate in _held.Values)
            {
                gate.Set();
            }
        }

        private Result<VulkanPipeline> Run(Build build)
        {
            Started.Enqueue(build);
            if (_held.TryGetValue(build.Pixel, out ManualResetEventSlim? gate))
                gate.Wait();

            if (_refused.ContainsKey(build.Vertex) || _refused.ContainsKey(build.Pixel))
                return Result.Failure("The test refuses the pipeline.");

            VulkanPipeline built = new() { Pipeline = default, BindPoint = VkPipelineBindPoint.Graphics };
            _built.TryAdd(built, build);

            return Result.Success(built);
        }
    }
}
