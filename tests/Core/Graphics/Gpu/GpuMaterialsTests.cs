using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization.Metadata;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Gem;
using Magic.Graphics;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Testing;
using Magic.Threading;
using Magic.Utils;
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

    // The texture that the paint sets, when its shader has a field for it.
    private const ulong WallId = 10;

    // The paint's shader has no file, so its struct has no name.
    private const string ShaderStruct = "";

    private static readonly TestAsset _paint = new("Paint.paint", PaintId, nameof(Material), "0.25");

    private static readonly TestAsset _wall = new("Wall.tex", WallId, nameof(Texture));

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

        Assert.False(materials.TryGet(CreateInstance(PaintId), out _));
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
        using RenderTestRun run = new();

        bool isThere = run.Materials.TryGetParams(CreateInstance(PaintId), out _, out _);

        Assert.False(isThere);
    }

    [Fact]
    public void AnInstanceWithAnOverrideHasItsOwnParams()
    {
        using RenderTestRun run = CreateRenderTestRun();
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
    public void ATextureInAFieldOfNumbersIsLogged()
    {
        using RenderTestRun run = CreateRenderTestRun();
        MaterialParam texture = new() { Texture = new AssetHandle<Texture>(5) };
        MaterialInstance instance = CreateInstance(PaintId) with { Overrides = new() { ["Tint"] = texture } };

        SettleParams(run, instance);

        Assert.Contains(run.Lines, static line => line.Contains("the param does not fit", StringComparison.Ordinal));
    }

    [Fact]
    public void TheDefaultParamsOfAShaderAreWhatTheGpuWrote()
    {
        using RenderTestRun run = new();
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

    [Fact]
    public void AMaterialWhoseFileChangedHasItsNewParams()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        Settle(run, materials, CreateInstance(PaintId));
        run.WriteAsset<Material>("Paint.paint", PaintId, "0.75");
        materials.Reload(PaintId);

        UpdateUntil(run, materials, () => GetRow(materials, CreateInstance(PaintId))[0] != 0.25f);

        Assert.Equal([0.75f, 0.5f, 0.75f, 1], GetRow(materials, CreateInstance(PaintId)));
    }

    [Fact]
    public void AMaterialWhoseFileIsGoneKeepsItsParams()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        Settle(run, materials, CreateInstance(PaintId));
        int errors = run.Logged.Errors.Count;
        run.DeleteAsset("Paint.paint");
        materials.Reload(PaintId);

        // Nothing but its error shows that a load failed whose material stays.
        UpdateUntil(run, materials, () => run.Logged.Errors.Count > errors);

        Assert.Equal([0.25f, 0.5f, 0.75f, 1], GetRow(materials, CreateInstance(PaintId)));
    }

    [Theory]
    [InlineData(PaintId)]
    [InlineData(ShaderId)]
    [InlineData(WallId)]
    public void AMaterialWhoseFilesChangedWhileItWasUnloadedHasANewLook(ulong changed)
    {
        using TestRun run = CreateRun();
        FakeShaderCompiler compiler = new();
        compiler.Fields[ShaderStruct] = [new("Tint", 0, 16, "float4"), new("Map", 16, 4, "TextureRef")];
        GpuMaterials materials = Create(run, new FakeGraphicsApi(), compiler, out GpuTextures textures);
        MaterialInstance paint = CreateInstance(PaintId);
        UpdateUntil(run, materials, () => materials.TryGet(paint, out _), textures);
        materials.TryGet(paint, out GpuMaterial before);
        materials.Update(TestGpu.CreateFrame(0), keepSinceSec: 1);

        materials.Reload(changed);
        UpdateUntil(run, materials, () => materials.TryGet(paint, out _), textures);

        materials.TryGet(paint, out GpuMaterial after);
        Assert.True(after.Look > before.Look);
    }

    [Fact]
    public void AMaterialThatWasUnloadedAndDidNotChangeHasItsLook()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        GpuMaterial before = Settle(run, materials, CreateInstance(PaintId));
        materials.Update(TestGpu.CreateFrame(0), keepSinceSec: 1);

        materials.Reload(MissingId);
        GpuMaterial after = Settle(run, materials, CreateInstance(PaintId));

        Assert.Equal(before.Look, after.Look);
    }

    [Fact]
    public void AnOverrideThatIsSetAfterAChangeGivesNoNewLook()
    {
        using TestRun run = CreateRun();
        GpuMaterials materials = Create(run, new FakeGraphicsApi());
        materials.Reload(PaintId);
        GpuMaterial before = Settle(run, materials, CreateTinted(0.5f));

        GpuMaterial after = Settle(run, materials, CreateTinted(1));

        Assert.Equal(before.Look, after.Look);
    }

    [Fact]
    public void AnOverrideThatIsSetAfterTheChangeLandedHasANewerLookThanOneBeforeIt()
    {
        FakeGraphicsApi api = new() { ReadBackBytes = CreateDefaults(gloss: 0.25f) };
        using TestRun run = CreateRun();
        FakeShaderCompiler compiler = new();
        compiler.Fields[ShaderStruct] = [new("Tint", 0, 16, "float4"), new("Gloss", 16, 4, "")];
        GpuMaterials materials = Create(run, api, compiler, out _);
        Settle(run, materials, CreateInstance(PaintId));
        api.ReadBackBytes = CreateDefaults(gloss: 0.75f);
        api.ShaderState = GpuState.Loading;
        materials.Reload(ShaderId);
        // The new defaults are not read yet, so this one shows the shader as it was.
        GpuMaterial before = Settle(run, materials, CreateTinted(0.5f));
        api.ShaderState = GpuState.Ready;
        UpdateUntil(run, materials, () => GetRow(materials, CreateInstance(PaintId))[4] != 0.25f);

        GpuMaterial after = Settle(run, materials, CreateTinted(1));

        Assert.True(after.Look > before.Look);
    }

    [Fact]
    public void ATextureThatLoadedAgainIsInTheRowOfEachMaterialThatUsesIt()
    {
        using TestRun run = CreateRun();
        FakeShaderCompiler compiler = new();
        compiler.Fields[ShaderStruct] = [new("Tint", 0, 16, "float4"), new("Map", 16, 4, "TextureRef")];
        GpuMaterials materials = Create(run, new FakeGraphicsApi(), compiler, out GpuTextures textures);
        MaterialInstance paint = CreateInstance(PaintId);
        MaterialInstance red = paint with { Overrides = new() { ["Tint"] = new Color(1, 0, 0) } };
        MaterialParam wall = new() { Texture = new AssetHandle<Texture>(WallId) };
        UpdateUntil(run, materials, () => materials.TryGet(paint, out _) && materials.TryGet(red, out _), textures);
        textures.Get(wall, out uint before, out _);
        textures.Reload(WallId);
        run.UpdateUntil(() =>
        {
            textures.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);
            textures.Get(wall, out uint now, out _);

            return now != before;
        });

        materials.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

        textures.Get(wall, out uint after, out _);
        Assert.Equal((after, after), (GetTexture(paint), GetTexture(red)));
        uint GetTexture(MaterialInstance instance) => BitConverter.SingleToUInt32Bits(GetRow(materials, instance)[4]);
    }

    [Fact]
    public void AMaterialWhoseShaderChangedHasTheNewDefaults()
    {
        FakeGraphicsApi api = new() { ReadBackBytes = CreateDefaults(gloss: 0.25f) };
        using TestRun run = CreateRun();
        FakeShaderCompiler compiler = new();
        compiler.Fields[ShaderStruct] = [new("Tint", 0, 16, "float4"), new("Gloss", 16, 4, "")];
        GpuMaterials materials = Create(run, api, compiler, out _);
        Settle(run, materials, CreateInstance(PaintId));
        api.ReadBackBytes = CreateDefaults(gloss: 0.75f);
        materials.Reload(ShaderId);

        UpdateUntil(run, materials, () => GetRow(materials, CreateInstance(PaintId))[4] != 0.25f);

        Assert.Equal([0.25f, 0.5f, 0.75f, 1, 0.75f], GetRow(materials, CreateInstance(PaintId))[..5]);
    }

    [Fact]
    public void AMaterialWhoseShaderBrokeStaysInUse()
    {
        using TestRun run = CreateRun();
        FakeShaderCompiler compiler = new();
        GpuMaterials materials = Create(run, new FakeGraphicsApi(), compiler, out _);
        GpuMaterial before = Settle(run, materials, CreateInstance(PaintId));
        int errors = run.Logged.Errors.Count;
        compiler.Broken.Add(ShaderStruct);
        materials.Reload(ShaderId);

        UpdateUntil(run, materials, () => run.Logged.Errors.Count > errors);

        materials.TryGet(CreateInstance(PaintId), out GpuMaterial after);
        Assert.Equal(before, after);
    }

    // A run whose project holds the file of the paint, a material that sets the tint and the map of its shader, and
    // the file of the texture of the map. The text of the paint is the red of the tint.
    private static TestRun CreateRun() => new([_paint, _wall], ProvidePaint);

    private static RenderTestRun CreateRenderTestRun() => new([_paint], ProvidePaint);

    private static void ProvidePaint(GemRegistration gem) =>
        gem.Provides(static _ => new TextImporter<Material>(".paint", ReadPaint))
            .Provides(static _ => new FixedImporter<Texture>(
                ".tex",
                new Texture
                {
                    Width = 1,
                    Height = 1,
                    Format = TextureFormat.Rgba8Unorm,
                    Pixels = new byte[4],
                    Levels = [new TextureLevel(1, 1, 0, 4)],
                }
            ));

    private static Result<Material> ReadPaint(string text) =>
        Result.Success(
            new Material
            {
                Shader = new AssetHandle<Shader>(ShaderId),
                Params =
                {
                    ["Tint"] = new Color(float.Parse(text, CultureInfo.InvariantCulture), 0.5f, 0.75f),
                    ["Map"] = new MaterialParam { Texture = new AssetHandle<Texture>(WallId) },
                },
            }
        );

    // The default row that the GPU writes for a shader whose number after its tint is the gloss.
    private static byte[] CreateDefaults(float gloss) => MemoryMarshal.AsBytes([0, 0, 0, 0, gloss]).ToArray();

    // The numbers of the row of the instance.
    private static float[] GetRow(GpuMaterials materials, MaterialInstance instance)
    {
        materials.TryGetParams(instance, out _, out ReadOnlySpan<byte> row);

        return MemoryMarshal.Cast<byte, float>(row).ToArray();
    }

    // Updates the materials, after the textures that they sample, until done holds.
    private static void UpdateUntil(
        TestRun run,
        GpuMaterials materials,
        Func<bool> done,
        GpuTextures? textures = null
    ) =>
        run.UpdateUntil(() =>
        {
            textures?.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);
            materials.Update(TestGpu.CreateFrame(0), keepSinceSec: 0);

            return done();
        });

    // Runs frames until the params of the instance are there.
    private static void SettleParams(RenderTestRun run, MaterialInstance instance) =>
        run.UpdateUntil(() =>
        {
            run.UpdateMaterials(run.BeginFrame());
            run.Present();

            return run.Materials.TryGetParams(instance, out _, out _);
        });

    // The materials of the assets of the run, over the GPU in memory and a compiler that reflects one struct.
    private static GpuMaterials Create(TestRun run, FakeGraphicsApi api) =>
        Create(run, api, new FakeShaderCompiler(), out _);

    private static GpuMaterials Create(
        TestRun run,
        FakeGraphicsApi api,
        FakeShaderCompiler compiler,
        out GpuTextures textures
    )
    {
        Log log = run.Get<Log>();
        RenderGraph graph = new(new RenderState(log), log);
        GpuResources resources = new(api, run.Get<Threads>(), graph, run.Get<Magic.Debugging.Metrics>());
        graph.Gpu = resources;
        Assets assets = run.Get<Assets>();
        textures = new GpuTextures(assets, resources, new TextureSettings(log), log);

        return new GpuMaterials(
            assets,
            resources,
            graph,
            compiler,
            textures,
            new GpuFailures(resources, graph, log),
            log
        );
    }

    private static MaterialInstance CreateInstance(ulong material) =>
        new() { Handle = new AssetHandle<Material>(material) };

    // The paint with an override of its tint, as a game that animates the tint sets one.
    private static MaterialInstance CreateTinted(float red) =>
        CreateInstance(PaintId) with
        {
            Overrides = new() { ["Tint"] = new Color(red, 0, 0) },
        };

    // The paint that the assets of the run hold, which the materials draw.
    private static Material LoadPaint(TestRun run) =>
        run.Wait(run.Get<Assets>().LoadAsync(new AssetHandle<Material>(PaintId), null, CancellationToken.None)).Value
        ?? throw new InvalidOperationException("The paint did not load.");

    // Sets a member that is init only in C# through its JSON type, as the set command of the CLI does.
    private static void SetMember<T>(TestRun run, T of, string name, object value)
        where T : class
    {
        JsonTypeInfo type =
            run.Get<JsonFormat>().FindJsonType(typeof(T)).Value
            ?? throw new InvalidOperationException($"The format has no {typeof(T).Name}.");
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
