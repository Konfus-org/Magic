using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Magic.Ecs.Components;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Projects;
using Magic.Testing;
using Magic.Threading;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The materials on the GPU: a material is there when it and its shader loaded and its row is packed, a material
/// that did not load draws with the row of a failure, and a row unloads when no frame asks for it.
/// </summary>
public sealed class GpuMaterialsTests
{
    private const ulong PaintId = 7;

    // The id of no file of the project.
    private const ulong MissingId = 8;

    // The module of the shader of the paint. The fake compiler knows each module, so it needs no file.
    private const ulong ShaderId = 9;

    [Fact]
    public void TheFirstAskGivesNoMaterialWhileItLoads()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());

        bool isThere = materials.TryGet(Instance(PaintId), out _);

        Assert.False(isThere);
    }

    [Fact]
    public void AMaterialIsPendingWhileItsShaderIsBuilt()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi { ShaderState = GpuState.Loading });
        materials.TryGet(Instance(PaintId), out _);

        materials.Update(At(0), keepSinceSec: 0);

        Assert.NotEqual(0, materials.PendingCount);
    }

    [Fact]
    public void AMaterialThatLoadedShowsNoFailure()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());

        GpuMaterial paint = Settle(run, materials, Instance(PaintId));

        Assert.Equal(0u, paint.Failure);
    }

    [Fact]
    public void TheRowOfAMaterialHoldsItsParams()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        Settle(run, materials, Instance(PaintId));

        materials.TryGetParams(Instance(PaintId), out _, out ReadOnlySpan<byte> row);

        Assert.Equal([0.25f, 0.5f, 0.75f, 1], MemoryMarshal.Cast<byte, float>(row).ToArray());
    }

    [Fact]
    public void AMaterialThatDidNotLoadDrawsWithTheRowOfTheFailureOfAMaterial()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());

        GpuMaterial missing = Settle(run, materials, Instance(MissingId));

        materials.TryGetFailure(FailureKind.Material, out GpuMaterial failure);
        Assert.Equal(failure.Row, missing.Row);
    }

    [Fact]
    public void AMaterialThatDidNotLoadNamesARowOfTheFailureTable()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());

        GpuMaterial missing = Settle(run, materials, Instance(MissingId));

        Assert.NotEqual(0u, missing.Failure);
    }

    [Fact]
    public void ARowThatNoFrameAsksForUnloads()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        Settle(run, materials, Instance(PaintId));

        materials.Update(At(20), keepSinceSec: 10);

        Assert.False(materials.TryGet(Instance(PaintId), out _));
    }

    [Fact]
    public void ARowThatAFrameAskedForSinceTheKeepTimeStays()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        Settle(run, materials, Instance(PaintId));
        materials.Update(At(15), keepSinceSec: 0);
        materials.TryGet(Instance(PaintId), out _);

        materials.Update(At(20), keepSinceSec: 10);

        Assert.True(materials.TryGet(Instance(PaintId), out _));
    }

    // A run whose project holds the file of the paint: a material that sets the tint of its shader.
    private static TestRun CreateRun() =>
        new(
            [new TestAsset("Paint.paint", PaintId, nameof(Material))],
            gem =>
                gem.Provides(_ => new FixedImporter<Material>(
                    ".paint",
                    new Material
                    {
                        Shader = new AssetHandle<Shader>(ShaderId),
                        Params = { ["Tint"] = new Color(0.25f, 0.5f, 0.75f) },
                    }
                ))
        );

    // The materials of the assets of the run, over the GPU in memory and a compiler that reflects one struct.
    private static GpuMaterials Create(TestRun run, FakeGraphicsApi api)
    {
        RenderGraph graph = new(new RenderState());
        Resources resources = new(api, run.Get<Threads>(), graph);
        Assets assets = run.Get<Assets>();

        return new GpuMaterials(
            assets,
            resources,
            graph,
            new Compiler(),
            new GpuTextures(assets, resources, new TextureSettings()),
            new GpuFailures(resources)
        );
    }

    private static MaterialInstance Instance(ulong material) => new() { Handle = new AssetHandle<Material>(material) };

    // Asks for the material in each frame until it is there, and gives it then. Workers load the file and reflect
    // the shader, so the material has no frame in which it must arrive.
    private static GpuMaterial Settle(TestRun run, GpuMaterials materials, MaterialInstance instance)
    {
        GpuMaterial material = default;
        run.UpdateUntil(() =>
        {
            materials.Update(At(0), keepSinceSec: 0);

            return materials.TryGet(instance, out material);
        });

        return material;
    }

    // The frame of the render thread at the time sec.
    private static RenderFrame At(double sec) =>
        new(
            new Frame
            {
                Index = 0,
                AppSec = sec,
                AppDeltaSec = 0,
                SimSec = sec,
                SimDeltaSec = 0,
            },
            null,
            null,
            new RenderState()
        );

    // Reflects each material shader as a struct with one field: a colour named Tint. The failures draw with a
    // colour too, so the struct has room for it.
    private sealed class Compiler : IShaderCompiler
    {
        public Task<Result<CompiledShader>> CompileAsync(ShaderEntry entry, CancellationToken cancel) =>
            Task.FromResult<Result<CompiledShader>>(Result.Failure("The test compiles no shader."));

        public Task<Result<ImmutableArray<ShaderField>>> ReflectAsync(
            ShaderTypeArgument type,
            CancellationToken cancel
        ) => Task.FromResult(Result.Success<ImmutableArray<ShaderField>>([new ShaderField("Tint", 0, 16, "float4")]));

        public Task<Result<long>> ReflectConstantAsync(
            ShaderTypeArgument type,
            string name,
            CancellationToken cancel
        ) => Task.FromResult<Result<long>>(Result.Failure("The struct has no such constant."));

        public Task<Result<bool>> ReflectConformsAsync(
            ShaderTypeArgument type,
            string contract,
            CancellationToken cancel
        ) => Task.FromResult(Result.Success(false));
    }
}
