using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Testing;
using Magic.Threading;
using Magic.Utils;
using Magic.VulkanGraphics.Pipelines;
using Vortice.Vulkan;
using Xunit;

namespace Magic.VulkanGraphics.Tests.Pipelines;

/// <summary>
/// A compute shader that did not compile, from the edit that repairs its file until the new compile lands.
/// </summary>
/// <remarks>
/// The shader is the one that writes the default params of a material, as the materials ask for its state only one time
/// after each edit.
/// </remarks>
public sealed class VulkanShadersRepairTests
{
    // The module of the material shader. The fake compiler knows each module, so it needs no file.
    private const ulong PaintModule = 9;

    private const string WriteDefaults = "WriteMaterialDefaults";

    [Fact]
    public void AFailedShaderIsLoadingWhileItsRepairCompiles()
    {
        using RenderTestRun run = new();
        using VulkanShaders shaders = CreateShaders(run);
        ShaderEntry defaults = CreateDefaultsEntry(run);
        run.UpdateUntil(() => shaders.GetState(defaults) == GpuState.Failed);
        HoldCompile(run);

        shaders.Reload(PaintModule);

        Assert.Equal(GpuState.Loading, shaders.GetState(defaults));
    }

    [Fact]
    public void AFailedShaderWhoseRepairDoesNotCompileFailsAgain()
    {
        using RenderTestRun run = new();
        using VulkanShaders shaders = CreateShaders(run);
        ShaderEntry defaults = CreateDefaultsEntry(run);
        run.UpdateUntil(() => shaders.GetState(defaults) == GpuState.Failed);
        TaskCompletionSource<Result<CompiledShader>> repair = HoldCompile(run);
        shaders.Reload(PaintModule);

        repair.SetResult(Result.Failure("Another bad line."));
        run.UpdateUntil(() => shaders.GetState(defaults) != GpuState.Loading);

        Assert.Equal(GpuState.Failed, shaders.GetState(defaults));
    }

    [Fact]
    public void ARepairedMaterialShaderIsReadyWithNoSecondEdit()
    {
        using RenderTestRun run = new();
        using VulkanShaders shaders = CreateShaders(run);
        ShaderEntry defaults = CreateDefaultsEntry(run);
        AssetHandle<Shader> paint = new(PaintModule);
        float[] initializers = [0.1f, 0.2f, 0.3f, 0.4f];
        run.Api.ReadBackBytes = MemoryMarshal.AsBytes(initializers.AsSpan()).ToArray();
        run.UpdateUntil(() => RunFrame() == GpuState.Failed);
        TaskCompletionSource<Result<CompiledShader>> repair = HoldCompile(run);
        shaders.Reload(PaintModule);
        run.ReloadMaterials(PaintModule);
        // The reflection of the repaired file is there, so the materials ask for the shader while it still compiles.
        RunFrame();

        repair.SetResult(Result.Success(CreateCompiled()));
        run.UpdateUntil(() => RunFrame() == GpuState.Ready);

        run.Materials.GetDefaultParams(paint, out ReadOnlySpan<byte> bytes);
        Assert.Equal(initializers, MemoryMarshal.Cast<byte, float>(bytes).ToArray());

        // Draws a frame of the materials over the state that the provider gives, and gives the state of the paint.
        GpuState RunFrame()
        {
            run.Api.ShaderStates[WriteDefaults] = shaders.GetState(defaults);
            run.UpdateMaterials(run.BeginFrame());
            run.Present();

            return run.Materials.GetDefaultParams(paint, out _);
        }
    }

    private static VulkanShaders CreateShaders(RenderTestRun run) =>
        new(
            run.Compiler,
            new ComputePipelines(),
            static _ => GpuFormat.Unknown,
            static _ => { },
            run.Get<Threads>(),
            run.Get<TimeProvider>(),
            run.Log
        );

    // The entry that writes the defaults of the paint, as the materials ask for it.
    private static ShaderEntry CreateDefaultsEntry(RenderTestRun run) =>
        new()
        {
            Module = run.Assets.Find<Shader>("Magic/Shaders/Material/Materials.slang"),
            Name = WriteDefaults,
            Stage = ShaderStage.Compute,
            TypeArguments = [ShaderTypeArgument.CreateForMaterial(run.Assets, new AssetHandle<Shader>(PaintModule))],
        };

    // Makes the next compile run until the test gives its result.
    private static TaskCompletionSource<Result<CompiledShader>> HoldCompile(RenderTestRun run)
    {
        TaskCompletionSource<Result<CompiledShader>> held = new();
        run.Compiler.Compiles[WriteDefaults] = held.Task;

        return held;
    }

    private static CompiledShader CreateCompiled() =>
        new()
        {
            Spirv = default,
            EntryPoint = WriteDefaults,
            GroupSize = (1u, 1u, 1u),
        };

    /// <summary>
    /// Builds each compute pipeline, and no draw pipeline.
    /// </summary>
    private sealed class ComputePipelines : IVulkanPipelines
    {
        public int Count => 0;

        public Result<VulkanPipeline> Create(CompiledShader compute, string name) =>
            Result.Success(new VulkanPipeline { Pipeline = default, BindPoint = VkPipelineBindPoint.Compute });

        public Result<VulkanPipeline> Create(
            CompiledShader vertex,
            CompiledShader pixel,
            in DrawShaders shaders,
            ReadOnlySpan<GpuFormat> colorFormats,
            GpuFormat depthFormat
        ) => Result.Failure("The test draws nothing.");
    }
}
