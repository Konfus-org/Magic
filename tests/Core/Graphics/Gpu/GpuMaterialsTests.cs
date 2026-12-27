using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization.Metadata;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Testing;
using Magic.Threading;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Graphics.Gpu;

/// <summary>
/// The materials on the GPU, from their first ask until no frame asks for them.
/// </summary>
/// <remarks>
/// A material is there when it and its shader loaded and its row is packed. A material that did not load draws with the
/// row of a failure. A row unloads when no frame asks for it.
/// </remarks>
public sealed class GpuMaterialsTests
{
    private const ulong PaintId = 7;

    // The id of no file of the project.
    private const ulong MissingId = 8;

    // The module of the shader of the paint. The fake compiler knows each module, so it needs no file.
    private const ulong ShaderId = 9;

    private static readonly TestAsset _paint = new("Paint.paint", PaintId, nameof(Material));

    [Fact]
    public void TheFirstAskGivesNoMaterialWhileItLoads()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());

        bool isThere = materials.TryGet(CreateInstance(PaintId), out _);

        Assert.False(isThere);
    }

    [Fact]
    public void AMaterialIsPendingWhileItsShaderIsBuilt()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi { ShaderState = GpuState.Loading });
        materials.TryGet(CreateInstance(PaintId), out _);

        materials.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        Assert.NotEqual(0, materials.PendingCount);
    }

    [Fact]
    public void AMaterialThatLoadedShowsNoFailure()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());

        GpuMaterial paint = Settle(run, materials, CreateInstance(PaintId));

        Assert.Equal(0u, paint.Failure);
    }

    [Fact]
    public void TheRowOfAMaterialHoldsItsParams()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        Settle(run, materials, CreateInstance(PaintId));

        materials.TryGetParams(CreateInstance(PaintId), out _, out ReadOnlySpan<byte> row);

        Assert.Equal([0.25f, 0.5f, 0.75f, 1], MemoryMarshal.Cast<byte, float>(row).ToArray());
    }

    [Fact]
    public void AMaterialThatDidNotLoadDrawsWithTheRowOfTheFailureOfAMaterial()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());

        GpuMaterial missing = Settle(run, materials, CreateInstance(MissingId));

        materials.TryGetFailure(AssetFailureKind.Material, out GpuMaterial failure);
        Assert.Equal(failure.Row, missing.Row);
    }

    [Fact]
    public void AMaterialThatDidNotLoadNamesARowOfTheFailureTable()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());

        GpuMaterial missing = Settle(run, materials, CreateInstance(MissingId));

        Assert.NotEqual(0u, missing.Failure);
    }

    [Fact]
    public void ARowThatNoFrameAsksForUnloads()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        Settle(run, materials, CreateInstance(PaintId));

        materials.Update(TestGpu.CreateFrame(20), keepSinceSec: 10);

        Assert.False(materials.TryGet(CreateInstance(PaintId), out _));
    }

    [Fact]
    public void ARowThatAFrameAskedForSinceTheKeepTimeStays()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        Settle(run, materials, CreateInstance(PaintId));
        materials.Update(TestGpu.CreateFrame(15), keepSinceSec: 0);
        materials.TryGet(CreateInstance(PaintId), out _);

        materials.Update(TestGpu.CreateFrame(20), keepSinceSec: 10);

        Assert.True(materials.TryGet(CreateInstance(PaintId), out _));
    }

    [Fact]
    public void AChangeOfTheTransparencyOfADrawnMaterialShowsInTheNextFrame()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        Settle(run, materials, CreateInstance(PaintId));
        LoadPaint(run).Transparency = Transparency.Masked;

        materials.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        materials.TryGet(CreateInstance(PaintId), out GpuMaterial paint);
        Assert.Equal(AlphaMode.Mask, paint.AlphaMode);
    }

    [Fact]
    public void AMemberOfTheTransmissionThatTheCliSetsShowsInTheNextFrame()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        Material material = LoadPaint(run);
        material.Transmission = new MaterialTransmission();
        Settle(run, materials, CreateInstance(PaintId));
        SetMember(run, material.Transmission, nameof(MaterialTransmission.Specular), 0.5f);

        materials.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        materials.TryGet(CreateInstance(PaintId), out GpuMaterial paint);
        Assert.Equal(BatchPhase.Transmissive, paint.Phase);
    }

    [Fact]
    public void AMaterialWhoseParamsAreReplacedShowsTheNewParamsInTheNextFrame()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        Settle(run, materials, CreateInstance(PaintId));
        MaterialParamDictionary replaced = new() { ["Tint"] = new Color(0.75f, 0.5f, 0.25f) };
        SetMember(run, LoadPaint(run), nameof(Material.Params), replaced);

        materials.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        materials.TryGetParams(CreateInstance(PaintId), out _, out ReadOnlySpan<byte> row);
        Assert.Equal([0.75f, 0.5f, 0.25f, 1], MemoryMarshal.Cast<byte, float>(row).ToArray());
    }

    [Fact]
    public void AMaterialThatWasNotAskedForHasNoParams()
    {
        using StepRun run = new();

        bool isThere = run.Materials.TryGetParams(CreateInstance(PaintId), out _, out _);

        Assert.False(isThere);
    }

    [Fact]
    public void AnInstanceWithAnOverrideHasItsOwnParams()
    {
        using StepRun run = CreateStepRun();
        MaterialInstance paint = CreateInstance(PaintId);
        MaterialInstance red = paint with { Overrides = new() { ["Tint"] = new Color(1, 0, 0) } };
        SettleParams(run, paint);
        SettleParams(run, red);

        run.Materials.TryGetParams(red, out _, out ReadOnlySpan<byte> redRow);

        run.Materials.TryGetParams(paint, out _, out ReadOnlySpan<byte> paintRow);
        Assert.Equal([1, 0, 0, 1], MemoryMarshal.Cast<byte, float>(redRow).ToArray());
        Assert.Equal([0.25f, 0.5f, 0.75f, 1], MemoryMarshal.Cast<byte, float>(paintRow).ToArray());
    }

    [Fact]
    public void ATextureInAFieldOfNumbersIsLoggedAndLeftOut()
    {
        using StepRun run = CreateStepRun();
        MaterialParam texture = new() { Texture = new AssetHandle<Texture>(5) };
        MaterialInstance instance = CreateInstance(PaintId) with { Overrides = new() { ["Tint"] = texture } };

        SettleParams(run, instance);

        Assert.Contains(run.Lines, static line => line.Contains("the param does not fit", StringComparison.Ordinal));
    }

    [Fact]
    public void TheDefaultParamsOfAShaderAreWhatTheGpuWrote()
    {
        using StepRun run = new();
        float[] initializers = [0.1f, 0.2f, 0.3f, 0.4f];
        run.Api.ReadBackBytes = MemoryMarshal.AsBytes(initializers.AsSpan()).ToArray();
        AssetHandle<Shader> shader = new(ShaderId);
        run.UpdateUntil(() =>
        {
            run.UpdateMaterials(run.BeginFrame());
            run.Present();

            return run.Materials.GetDefaultParams(shader, out _) == GpuState.Ready;
        });

        run.Materials.GetDefaultParams(shader, out ReadOnlySpan<byte> bytes);

        Assert.Equal(initializers, MemoryMarshal.Cast<byte, float>(bytes).ToArray());
    }

    // A run whose project holds the file of the paint: a material that sets the tint of its shader.
    private static TestRun CreateRun() => new([_paint], ProvidePaint);

    private static StepRun CreateStepRun() => new([_paint], ProvidePaint);

    private static void ProvidePaint(GemDescription gem) =>
        gem.Provides(static _ => new FixedImporter<Material>(
            ".paint",
            new Material
            {
                Shader = new AssetHandle<Shader>(ShaderId),
                Params = { ["Tint"] = new Color(0.25f, 0.5f, 0.75f) },
            }
        ));

    // Runs frames until the params of the instance are there.
    private static void SettleParams(StepRun run, MaterialInstance instance) =>
        run.UpdateUntil(() =>
        {
            run.UpdateMaterials(run.BeginFrame());
            run.Present();

            return run.Materials.TryGetParams(instance, out _, out _);
        });

    // The materials of the assets of the run, over the GPU in memory and a compiler that reflects one struct.
    private static GpuMaterials Create(TestRun run, FakeGraphicsApi api)
    {
        Log log = run.Get<Log>();
        RenderGraph graph = new(new RenderState(log), log);
        GpuResources resources = new(api, run.Get<Threads>(), graph);
        Assets assets = run.Get<Assets>();

        return new GpuMaterials(
            assets,
            resources,
            graph,
            new FakeShaderCompiler(),
            new GpuTextures(assets, resources, new TextureSettings(log), log),
            new GpuFailures(resources, log),
            log
        );
    }

    private static MaterialInstance CreateInstance(ulong material) =>
        new() { Handle = new AssetHandle<Material>(material) };

    // The paint that the assets of the run hold, which the materials draw.
    private static Material LoadPaint(TestRun run) =>
        run.Wait(run.Get<Assets>().LoadAsync(new AssetHandle<Material>(PaintId), null, CancellationToken.None)).Value
        ?? throw new InvalidOperationException("The paint did not load.");

    // Sets a member that is init only in C# through its JSON type, as the set command of the CLI does.
    private static void SetMember<T>(TestRun run, T of, string name, object value)
        where T : class
    {
        JsonTypeInfo type =
            run.Get<JsonDialect>().FindJsonType(typeof(T)).Value
            ?? throw new InvalidOperationException($"The dialect has no {typeof(T).Name}.");
        Action<object, object?> set =
            type.Properties.Single(member => member.Name == name).Set
            ?? throw new InvalidOperationException($"The member {name} cannot be set.");
        set(of, value);
    }

    // Asks for the material in each frame until it is there, and gives it then. Workers load the file and reflect
    // the shader, so the material has no frame in which it must arrive.
    private static GpuMaterial Settle(TestRun run, GpuMaterials materials, MaterialInstance instance)
    {
        GpuMaterial material = default;
        run.UpdateUntil(() =>
        {
            materials.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

            return materials.TryGet(instance, out material);
        });

        return material;
    }
}
