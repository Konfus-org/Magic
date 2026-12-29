using System.Collections.Immutable;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;
using Color = Magic.Media.Color;

namespace Magic.Tests.Graphics;

/// <summary>
/// The frames that Core draws around the render steps of the gems: a view for each camera, the picture of each view in
/// the window, and the screenshots.
/// </summary>
/// <remarks>
/// A gem of the test paints each view, as a renderer does, and keeps the views that it got. The window has 64 by 32
/// pixels.
/// </remarks>
public sealed class RenderingTests
{
    // The pass that draws the views of a porous mesh, which the bake of its occlusion reads.
    private const string BakeViews = "Bake occlusion views";

    // The files of the crate that some tests draw: its model, its material, and the texture and the shader of
    // that material.
    private const ulong CrateId = 7;

    private const ulong PaintId = 8;

    private const ulong WallId = 9;

    private const ulong ShaderId = 10;

    // The struct of the shader of the paint, which has the name of its file.
    private const string ShaderStruct = "Paint";

    [Fact]
    public void EachCameraDrawsItsPartOfTheWindow()
    {
        FakeRenderer painter = new();
        using TestRun run = CreateRun(new FakeGraphicsApi { Window = new(64, 32) }, painter);
        CreateCamera(run, new Vector3(1, 0, 0), ScreenSection.Left);
        CreateCamera(run, new Vector3(2, 0, 0), ScreenSection.Right);

        Render(run);

        Assert.Equal(
            [(1f, new Rectangle(0, 0, 32, 32)), (2f, new Rectangle(32, 0, 32, 32))],
            painter
                .Views.OrderBy(static view => view.Section.X)
                .Select(static view => (view.Matrices.Position.X, view.Section))
        );
    }

    [Fact]
    public void AWorldWithNoCameraFillsTheWindowWithOneView()
    {
        FakeRenderer painter = new();
        using TestRun run = CreateRun(new FakeGraphicsApi { Window = new(64, 32) }, painter);

        Render(run);

        Assert.Equal(new Rectangle(0, 0, 64, 32), Assert.Single(painter.Views).Section);
    }

    [Fact]
    public void ThePictureOfAViewGoesToItsPartOfTheWindow()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        using TestRun run = CreateRun(api, new FakeRenderer());
        CreateCamera(run, default, ScreenSection.Right);

        Render(run);

        GpuCommand blit = Assert.Single(api.Passes.GetCommands(GpuCommandKind.BlitTexture));
        Assert.Equal((api.WindowTarget.Id, new Rectangle(32, 0, 32, 32)), (blit.Id2, GetPart(blit)));
    }

    [Fact]
    public void APictureOfAnotherShapeIsInTheMiddleOfTheWindow()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        using TestRun run = CreateRun(api, new FakeRenderer());
        UpscalingSettings upscaling = run.Get<UpscalingSettings>();
        upscaling.Enabled = true;
        upscaling.To = new Size(100, 100);

        Render(run);

        Assert.Equal(
            new Rectangle(16, 0, 32, 32),
            GetPart(Assert.Single(api.Passes.GetCommands(GpuCommandKind.BlitTexture)))
        );
    }

    [Fact]
    public void AStepOfTheExposureHalvesTheLight()
    {
        FakeRenderer painter = new();
        using TestRun run = CreateRun(new FakeGraphicsApi { Window = new(64, 32) }, painter);
        ViewSettings settings = run.Get<ViewSettings>();
        settings.Exposure = 3;
        Render(run);
        settings.Exposure = 4;

        Render(run);

        Assert.Equal(painter.Views[0].Exposure / 2, painter.Views[1].Exposure, tolerance: 0.0001f);
    }

    [Fact]
    public void AViewKnowsWhereItsCameraWasInTheFrameBefore()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        FakeRenderer painter = new();
        using TestRun run = CreateRun(api, painter);
        Entity camera = CreateCamera(run, new Vector3(1, 0, 0));
        Render(run);
        run.Get<World>().Entities.Set(camera, new Transform { Position = new Vector3(5, 0, 0) });

        Render(run);

        Matrix4x4.Invert(GetRow(api, painter.Views[1]).PreviousViewFromWorld, out Matrix4x4 before);
        Assert.Equal(new Vector3(1, 0, 0), before.Translation);
    }

    [Fact]
    public void AViewOfAnotherSizeHasNoFrameBefore()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        FakeRenderer painter = new();
        using TestRun run = CreateRun(api, painter);
        Entity camera = CreateCamera(run, new Vector3(1, 0, 0));
        Render(run);
        run.Get<World>().Entities.Set(camera, new Transform { Position = new Vector3(5, 0, 0) });
        api.Window = new(80, 40);

        Render(run);

        GpuView row = GetRow(api, painter.Views[1]);
        Assert.Equal(row.ViewFromWorld, row.PreviousViewFromWorld);
    }

    [Fact]
    public void AViewThatAGemAsksForIsDrawnButNotShown()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        FakeRenderer painter = new()
        {
            Capture = new CaptureView(new Vector3(0, 9, 0), Quaternion.Identity, 90, new(16, 16), 0),
        };
        using TestRun run = CreateRun(api, painter);
        CreateCamera(run, default);
        // The gem asks at a camera that the frame before drew.
        Render(run);

        Render(run);

        Assert.Equal([null, 0], painter.Views.TakeLast(2).Select(static view => view.CaptureOf));
        Assert.Equal(new Vector3(0, 9, 0), painter.Views[^1].Matrices.Position);
        Assert.Single(api.Passes.GetCommands(GpuCommandKind.BlitTexture));
    }

    [Fact]
    public void AnHdrScreenshotHoldsTheLightFromTheBottomRowUp()
    {
        FakeGraphicsApi api = new() { Window = new(1, 2) };
        using TestRun run = CreateRun(api, new FakeRenderer());
        // An exposure that multiplies the light by a half.
        run.Get<ViewSettings>().Exposure = -MathF.Log2(0.6f);
        Half[] pixels = [(Half)1, (Half)2, (Half)3, (Half)1, (Half)4, (Half)5, (Half)6, (Half)1];
        api.ReadBackBytes = MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray();
        run.Get<EventCoordinator>().Publish(new ScreenshotRequested("Shot.pfm"));

        Render(run);

        run.UpdateUntil(() => run.Files.FileExists("Shot.pfm"));
        byte[] file = run.Files.ReadBytes("Shot.pfm").Value ?? [];
        byte[] header = "PF\n1 2\n-1.0\n"u8.ToArray();
        Assert.Equal(header, file[..header.Length]);
        Assert.Equal(
            [8f, 10, 12, 2, 4, 6],
            MemoryMarshal
                .Cast<byte, float>(file.AsSpan(header.Length))
                .ToArray()
                .Select(static value => MathF.Round(value))
        );
    }

    [Fact]
    public void AScreenshotThatNoGemWritesTellsWhy()
    {
        using TestRun run = CreateRun(new FakeGraphicsApi { Window = new(1, 2) }, new FakeRenderer());
        run.Get<EventCoordinator>().Publish(new ScreenshotRequested("Shot.png"));
        ImmutableArray<ScreenshotFailed> failed = [];

        Render(run);

        run.UpdateUntil(() =>
        {
            failed = [.. failed, .. run.CreateNextFrame().Events.Get<ScreenshotFailed>()];

            return !failed.IsEmpty;
        });
        ScreenshotFailed only = Assert.Single(failed);
        Assert.Equal("Shot.png", only.Path);
        Assert.Contains("writes Textures", only.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ARunWithNoGpuRefusesAScreenshot()
    {
        using TestRun run = new();
        run.Get<EventCoordinator>().Publish(new ScreenshotRequested("Shot.png"));

        run.Update(run.CreateNextFrame());

        ScreenshotFailed failed = Assert.Single(run.CreateNextFrame().Events.Get<ScreenshotFailed>().ToArray());
        Assert.Equal("Shot.png", failed.Path);
        Assert.Contains("no GPU", failed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ARunWithAGpuDoesNotRefuseAScreenshot()
    {
        using TestRun run = CreateRun(new FakeGraphicsApi { Window = new(1, 2) }, new FakeRenderer());
        run.Get<EventCoordinator>().Publish(new ScreenshotRequested("Shot.png"));

        run.Update(run.CreateNextFrame());

        Assert.Empty(run.CreateNextFrame().Events.Get<ScreenshotFailed>().ToArray());
    }

    [Fact]
    public void AnAssetThatChangedIsLoadedAgainByTheGpuProvider()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        using TestRun run = CreateRun(api, new FakeRenderer());
        AssetHandle<Texture> wall = run.WriteAsset<Texture>("Wall.tex", WallId, "abcd");

        Render(run);

        Assert.Equal([wall.Id], api.Reloaded);
    }

    [Fact]
    public void AModelThatChangedDrawsItsNewMeshes()
    {
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(new FakeGraphicsApi { Window = new(64, 32) }, painter);
        RenderUntil(run, () => painter.World is { InstanceCount: 1 });
        run.WriteAsset<Model>("Crate.mesh", CrateId, "2");

        RenderUntil(run, () => painter.World is not { InstanceCount: 1 });

        Assert.Equal(2, painter.World?.InstanceCount);
    }

    [Fact]
    public void AMaterialThatChangedDrawsWithItsNewParams()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(api, painter);
        RenderUntil(run, () => painter.World is { InstanceCount: 1 });
        run.WriteAsset<Material>("Paint.paint", PaintId, "0.75");

        RenderUntil(run, () => GetTint(api, painter).X != 0.25f);

        Assert.Equal(new Vector4(0.75f, 0.5f, 0.25f, 1), GetTint(api, painter));
    }

    [Fact]
    public void ATextureThatChangedDrawsWithItsNewPixels()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(api, painter);
        RenderUntil(run, () => painter.World is { InstanceCount: 1 });
        GpuTexture before = GetMap(api, painter);
        run.WriteAsset<Texture>("Wall.tex", WallId, "dcba");

        RenderUntil(run, () => GetMap(api, painter) != before);

        Assert.Equal(Encoding.UTF8.GetBytes("dcba"), api.GetPixels(GetMap(api, painter)));
    }

    [Fact]
    public void APorousMeshThatLoadedAgainGetsItsOcclusionAgain()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(api, painter, isPorous: true);
        RenderUntil(run, () => HasOcclusionBake(api));
        uint first = GetMeshVersion(painter);
        run.WriteAsset<Model>("Crate.mesh", CrateId, "1");
        RenderUntil(run, () => GetMeshVersion(painter) != first);
        uint second = GetMeshVersion(painter);
        run.WriteAsset<Model>("Crate.mesh", CrateId, "1");

        // The third load is at the index of the first one, whose occlusion was baked.
        RenderUntil(run, () => GetMeshVersion(painter) != second && HasOcclusionBake(api));

        Assert.DoesNotContain(true, painter.World?.PendingOcclusion.ToArray() ?? []);
    }

    // What a gem keeps from the look of a mesh, such as an impostor, follows the version of the mesh. What it keeps from
    // the whole world, such as a probe's cube, follows the version of the instances.
    [Fact]
    public void ATextureThatChangedGivesTheMeshAndTheInstancesNewVersions()
    {
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(new FakeGraphicsApi { Window = new(64, 32) }, painter);
        RenderUntil(run, () => painter.World is { InstanceCount: 1 });
        (uint Mesh, uint? Instances) before = (GetMeshVersion(painter), painter.World?.InstancesVersion);
        run.WriteAsset<Texture>("Wall.tex", WallId, "dcba");

        RenderUntil(run, () => GetMeshVersion(painter) != before.Mesh);

        Assert.NotEqual(before.Instances, painter.World?.InstancesVersion);
    }

    [Fact]
    public void AMaterialThatChangedGivesTheMeshAndTheInstancesNewVersions()
    {
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(new FakeGraphicsApi { Window = new(64, 32) }, painter);
        RenderUntil(run, () => painter.World is { InstanceCount: 1 });
        (uint Mesh, uint? Instances) before = (GetMeshVersion(painter), painter.World?.InstancesVersion);
        run.WriteAsset<Material>("Paint.paint", PaintId, "0.75");

        RenderUntil(run, () => GetMeshVersion(painter) != before.Mesh);

        Assert.NotEqual(before.Instances, painter.World?.InstancesVersion);
    }

    [Fact]
    public void AShaderThatChangedGivesTheMeshAndTheInstancesNewVersions()
    {
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(new FakeGraphicsApi { Window = new(64, 32) }, painter);
        RenderUntil(run, () => painter.World is { InstanceCount: 1 });
        (uint Mesh, uint? Instances) before = (GetMeshVersion(painter), painter.World?.InstancesVersion);
        run.WriteAsset<Shader>("Paint.slang", ShaderId, "edited");

        RenderUntil(run, () => GetMeshVersion(painter) != before.Mesh);

        Assert.NotEqual(before.Instances, painter.World?.InstancesVersion);
    }

    [Fact]
    public void ATextureThatChangedGivesAllTheMeshesOfAModelOneVersion()
    {
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(new FakeGraphicsApi { Window = new(64, 32) }, painter, meshCount: "2");
        RenderUntil(run, () => painter.World is { InstanceCount: 2 });
        uint before = GetMeshVersion(painter);
        run.WriteAsset<Texture>("Wall.tex", WallId, "dcba");

        RenderUntil(run, () => GetMeshVersion(painter) != before);

        // The levels of detail of a model go when its meshes have different versions.
        Assert.Single((painter.World?.MeshList.ToArray() ?? []).Select(static mesh => mesh.Version).Distinct());
    }

    [Fact]
    public void AParamThatTheGameSetsKeepsTheVersionsOfTheMeshAndTheInstances()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(api, painter);
        RenderUntil(run, () => painter.World is { InstanceCount: 1 });
        (uint Mesh, uint? Instances) before = (GetMeshVersion(painter), painter.World?.InstancesVersion);
        Material? paint = run.Wait(
            run.Get<Assets>().LoadAsync(new AssetHandle<Material>(PaintId), null, CancellationToken.None)
        ).Value;
        paint?.Params["Tint"] = new Color(0.75f, 0.5f, 0.25f);

        RenderUntil(run, () => GetTint(api, painter).X != 0.25f);

        // A game sets a param in each frame of an animation, and must not draw each kept picture again for it.
        Assert.Equal(before, (GetMeshVersion(painter), painter.World?.InstancesVersion));
    }

    [Fact]
    public void AnOverrideThatTheGameAnimatesAfterAChangeKeepsTheVersionOfTheMesh()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(api, painter);
        RenderUntil(run, () => painter.World is { InstanceCount: 1 });
        uint first = GetMeshVersion(painter);
        run.WriteAsset<Material>("Paint.paint", PaintId, "0.75");
        RenderUntil(run, () => GetMeshVersion(painter) != first);
        World world = run.Get<World>();
        Entity crate = CreateCrate(world, CreateTinted(0.5f));
        RenderUntil(run, () => HasTint(api, painter, 0.5f));
        uint before = GetMeshVersion(painter);
        world.Entities.Mutate<Renderer>(crate).Materials = world.MaterialSets.Add(CreateTinted(1));

        RenderUntil(run, () => HasTint(api, painter, 1));

        Assert.Equal(before, GetMeshVersion(painter));
    }

    [Fact]
    public void APorousMeshWhoseTextureChangedGetsItsOcclusionAgain()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(api, painter, isPorous: true);
        RenderUntil(run, () => HasOcclusionBake(api));
        Render(run);
        run.WriteAsset<Texture>("Wall.tex", WallId, "dcba");

        RenderUntil(run, () => HasOcclusionBake(api));

        // The holes of the leaves are in the texture, and the bake lets light through them.
        Assert.Equal(Encoding.UTF8.GetBytes("dcba"), api.GetPixels(GetMap(api, painter)));
    }

    [Fact]
    public void APorousMeshWaitsForABakeShaderThatBuildsAgain()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        api.ShaderStates["BakeOcclusionPixel"] = GpuState.Reloading;
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(api, painter, isPorous: true);

        RenderUntil(run, () => painter.World is { InstanceCount: 1 });

        // The shader that was built before would bake the holes of the material as they were, and the mesh keeps them.
        Assert.Contains(true, painter.World?.PendingOcclusion.ToArray() ?? []);
    }

    [Fact]
    public void APorousMeshWhoseBakeShaderChangedGetsItsOcclusionAgain()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(api, painter, isPorous: true);
        RenderUntil(run, () => HasOcclusionBake(api));
        api.ShaderStates["BakeOcclusionPixel"] = GpuState.Reloading;
        Render(run);
        api.ShaderStates["BakeOcclusionPixel"] = GpuState.Ready;

        RenderUntil(run, () => HasOcclusionBake(api));

        Assert.DoesNotContain(true, painter.World?.PendingOcclusion.ToArray() ?? []);
    }

    // A provider starts to build a pipeline at its first draw, and leaves the draw out until the pipeline is there.
    [Fact]
    public void APorousMeshWhoseBakeWasLeftOutStillWaitsForItsOcclusion()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32), LeftOut = { BakeViews } };
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(api, painter, isPorous: true);
        RenderUntil(run, () => HasPass(api, BakeViews));

        Render(run);

        Assert.Contains(true, painter.World?.PendingOcclusion.ToArray() ?? []);
    }

    [Fact]
    public void APorousMeshWhoseBakeWasLeftOutKeepsItsVertices()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32), LeftOut = { BakeViews } };
        using TestRun run = CreateCrateRun(api, new FakeRenderer(), isPorous: true);

        RenderUntil(run, () => HasPass(api, BakeViews));

        // The pass that writes the vertices would find no surface in the views, and take their occlusion away.
        Assert.False(HasOcclusionBake(api));
    }

    [Fact]
    public void APorousMeshWhoseBakeWasLeftOutIsBakedOnceItsViewsDraw()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32), LeftOut = { BakeViews } };
        FakeRenderer painter = new();
        using TestRun run = CreateCrateRun(api, painter, isPorous: true);
        RenderUntil(run, () => HasPass(api, BakeViews));
        api.LeftOut.Clear();

        RenderUntil(run, () => HasOcclusionBake(api));

        Assert.DoesNotContain(true, painter.World?.PendingOcclusion.ToArray() ?? []);
    }

    [Fact]
    public void APorousMeshWhoseBakeShaderChangedInTheMiddleOfItsBakeDrawsItsViewsAgain()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        using TestRun run = CreateCrateRun(api, new FakeRenderer(), isPorous: true);
        RenderUntil(run, () => HasPass(api, BakeViews));
        api.ShaderStates["BakeOcclusionPixel"] = GpuState.Reloading;
        Render(run);
        api.ShaderStates["BakeOcclusionPixel"] = GpuState.Ready;

        Render(run);

        Assert.True(HasPass(api, BakeViews));
    }

    private static TestRun CreateRun(FakeGraphicsApi api, FakeRenderer painter)
    {
        TestRun run = new(
            FakeEcs.Register,
            gem => gem.Provides<IGraphicsApi>(_ => api).Provides<IShaderCompiler>(static _ => new FakeShaderCompiler()),
            painter.Register
        );
        run.Get<UpscalingSettings>().Enabled = false;
        run.Get<ViewSettings>().Resolution = Size.Empty;

        return run;
    }

    // A run whose world holds a crate, which draws a mesh for each count in the text of its model, with a material
    // whose text is the red of its tint and a texture whose text is its texel.
    private static TestRun CreateCrateRun(
        FakeGraphicsApi api,
        FakeRenderer painter,
        bool isPorous = false,
        string meshCount = "1"
    )
    {
        FakeShaderCompiler compiler = new();
        compiler.Fields[ShaderStruct] = [new("Tint", 0, 16, "float4"), new("Map", 16, 4, "TextureRef")];
        if (isPorous)
            compiler.Constants[(ShaderStruct, "Porous")] = 1;

        TestRun run = new(
            [
                new TestAsset("Crate.mesh", CrateId, nameof(Model), meshCount),
                new TestAsset("Paint.paint", PaintId, nameof(Material), "0.25"),
                new TestAsset("Wall.tex", WallId, nameof(Texture), "abcd"),
                new TestAsset("Paint.slang", ShaderId, nameof(Shader)),
            ],
            FakeEcs.Register,
            gem => gem.Provides<IGraphicsApi>(_ => api).Provides<IShaderCompiler>(_ => compiler),
            static gem =>
                gem.Provides(static _ => new TextImporter<Model>(".mesh", ReadModel))
                    .Provides(static _ => new TextImporter<Material>(".paint", ReadPaint))
                    .Provides(static _ => new TextImporter<Texture>(".tex", ReadTexture)),
            painter.Register
        );
        CreateCrate(run.Get<World>(), new MaterialInstance { Handle = new AssetHandle<Material>(PaintId) });

        return run;
    }

    private static Entity CreateCrate(World world, MaterialInstance material) =>
        world.Entities.Create([
            new Transform(),
            new Renderer { Model = new AssetHandle<Model>(CrateId), Materials = world.MaterialSets.Add(material) },
        ]);

    // The paint with an override of its tint.
    private static MaterialInstance CreateTinted(float red) =>
        new()
        {
            Handle = new AssetHandle<Material>(PaintId),
            Overrides = new() { ["Tint"] = new Color(red, 0, 0) },
        };

    private static Result<Model> ReadModel(string text)
    {
        Mesh mesh = new() { Vertices = new Vertex[3], Indices = new uint[] { 0, 1, 2 } };

        return Result.Success(
            new Model { Meshes = [.. Enumerable.Repeat(mesh, int.Parse(text, CultureInfo.InvariantCulture))] }
        );
    }

    private static Result<Material> ReadPaint(string text) =>
        Result.Success(
            new Material
            {
                Shader = new AssetHandle<Shader>(ShaderId),
                Params =
                {
                    ["Tint"] = new Color(float.Parse(text, CultureInfo.InvariantCulture), 0.5f, 0.25f),
                    ["Map"] = new MaterialParam { Texture = new AssetHandle<Texture>(WallId) },
                },
            }
        );

    private static Result<Texture> ReadTexture(string text) =>
        Result.Success(
            new Texture
            {
                Width = 1,
                Height = 1,
                Format = TextureFormat.Rgba8Unorm,
                Pixels = Encoding.UTF8.GetBytes(text),
                Levels = [new TextureLevel(1, 1, 0, 4)],
            }
        );

    // The tint in the material's row of the one instance of the crate.
    private static Vector4 GetTint(FakeGraphicsApi api, FakeRenderer painter) =>
        MemoryMarshal.Read<Vector4>(GetMaterialRow(api, painter));

    // Whether an instance draws with the tint of CreateTinted.
    private static bool HasTint(FakeGraphicsApi api, FakeRenderer painter, float red)
    {
        if (painter.World is not { } world)
            return false;

        byte[] materials = api.GetRows<byte>(world.Materials.Id);

        return api.GetRows<GpuInstance>(world.Instances.Id)
            .Take(world.InstanceCount)
            .Any(row => MemoryMarshal.Read<Vector4>(materials.AsSpan((int)row.Material)) == new Vector4(red, 0, 0, 1));
    }

    // The texture in that row, whose heap id is after the tint.
    private static GpuTexture GetMap(FakeGraphicsApi api, FakeRenderer painter) =>
        new(MemoryMarshal.Read<uint>(GetMaterialRow(api, painter)[16..]));

    private static ReadOnlySpan<byte> GetMaterialRow(FakeGraphicsApi api, FakeRenderer painter)
    {
        GpuWorld world = painter.World ?? throw new InvalidOperationException("The renderer got no world.");
        uint row = api.GetRows<GpuInstance>(world.Instances.Id)[0].Material;

        return api.GetRows<byte>(world.Materials.Id).AsSpan((int)row);
    }

    // The version of the mesh of the first instance of the crate; 0 while the crate does not draw.
    private static uint GetMeshVersion(FakeRenderer painter) =>
        painter.World is { InstanceCount: > 0 } world
            ? world.MeshList.ToArray().First(static mesh => mesh.Version != 0).Version
            : 0;

    // Whether the last frame wrote the occlusion of a mesh into its vertices.
    private static bool HasOcclusionBake(FakeGraphicsApi api) => HasPass(api, "Occlusion bake");

    private static bool HasPass(FakeGraphicsApi api, string name) => api.Passes.Any(pass => pass.Name == name);

    private static Entity CreateCamera(TestRun run, Vector3 position, ScreenSection section = ScreenSection.Full) =>
        run.Get<World>()
            .Entities.Create([
                new Transform { Position = position },
                new Camera { Target = new CameraTarget { Section = section } },
            ]);

    // Runs a frame of the game thread, and draws it.
    private static void Render(TestRun run)
    {
        Frame frame = run.CreateNextFrame();
        run.LateUpdate(frame);
        run.Render(frame);
    }

    // Draws frames until done holds, as workers load the assets. The first frame takes the changes that the test made.
    private static void RenderUntil(TestRun run, Func<bool> done)
    {
        Render(run);
        run.UpdateUntil(() =>
        {
            if (done())
                return true;

            Render(run);

            return false;
        });
    }

    private static GpuView GetRow(FakeGraphicsApi api, RenderView view) => api.GetRows<GpuView>(view.Row.Id)[0];

    // The part of the target that a blit fills.
    private static Rectangle GetPart(GpuCommand blit) =>
        new(
            (int)(blit.Offset2 >> 32),
            (int)(blit.Offset2 & uint.MaxValue),
            (int)(blit.Size >> 32),
            (int)(blit.Size & uint.MaxValue)
        );
}
