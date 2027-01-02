using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs.Components;
using Magic.Graphics.Api;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.PostProcessing.Tests;

/// <summary>
/// The effects of the volumes in a view: the camera effects as the volumes at the camera blend them, and a row for each
/// volume in sight of a point effect.
/// </summary>
/// <remarks>
/// The material with the id N is of the shader with the id N + 10, whose one param is a color.
/// </remarks>
public sealed class VolumeEffectsTests
{
    private const ulong Dim = 1;

    private const ulong Bright = 2;

    [Fact]
    public void AVolumeAtTheCameraGivesItsParams()
    {
        using RenderTestRun run = CreateRun();

        CameraView? view = RenderCameraView(run, [CreateCameraRow(Dim, blendDistance: 0)]);

        Assert.Equal((0.25f, 1f), GetEffect(view, Dim));
    }

    [Fact]
    public void AVolumeThatTheCameraIsNotInGivesNoEffect()
    {
        using RenderTestRun run = CreateRun();

        CameraView? view = RenderCameraView(run, [CreateCameraRow(Dim, blendDistance: 0)], new Vector3(20, 0, 0));

        Assert.Equal(0, view?.CameraEffects.Effects.Length);
    }

    [Fact]
    public void AVolumeWhoseBorderIsNearGivesAPartOfItsEffect()
    {
        using RenderTestRun run = CreateRun();

        // The camera is 1 meter in the box, which blends over 4.
        CameraView? view = RenderCameraView(run, [CreateCameraRow(Dim, blendDistance: 4)], new Vector3(4, 0, 0));

        Assert.Equal((0.25f, 0.25f), GetEffect(view, Dim));
    }

    [Fact]
    public void AVolumeOverAnotherTakesItsPlace()
    {
        using RenderTestRun run = CreateRun();
        MaterialInstance bright = CreateInstance(Dim, tint: 0.75f);

        CameraView? view = RenderCameraView(
            run,
            [CreateCameraRow(Dim, blendDistance: 0), CreateCameraRow(Dim, blendDistance: 0) with { Effect = bright }]
        );

        Assert.Equal((0.75f, 1f), GetEffect(view, Dim));
    }

    [Fact]
    public void AVolumeOverAnotherLeavesWhatItsWeightDoesNotCover()
    {
        using RenderTestRun run = CreateRun();
        MaterialInstance bright = CreateInstance(Dim, tint: 0.75f);

        // The upper volume has a weight of 0.5 at 2 meters from its border.
        CameraView? view = RenderCameraView(
            run,
            [CreateCameraRow(Dim, blendDistance: 0), CreateCameraRow(Dim, blendDistance: 4) with { Effect = bright }],
            new Vector3(3, 0, 0)
        );

        Assert.Equal((0.5f, 1f), GetEffect(view, Dim));
    }

    [Fact]
    public void TwoEffectsKeepParamsOfTheirOwn()
    {
        using RenderTestRun run = CreateRun();

        CameraView? view = RenderCameraView(
            run,
            [CreateCameraRow(Dim, blendDistance: 0), CreateCameraRow(Bright, blendDistance: 0)]
        );

        Assert.Equal([(0.25f, 1f), (0.5f, 1f)], [GetEffect(view, Dim), GetEffect(view, Bright)]);
    }

    [Fact]
    public void AVolumeOutOfSightHasNoRow()
    {
        using RenderTestRun run = CreateRun();

        CameraView? view = RenderCameraView(run, [], default, [CreateAmbianceRow(z: -100), CreateAmbianceRow(z: 100)]);

        Assert.Equal(1u, view?.PointEffects.FindRows(ViewPointEffects.AmbianceRows).Count);
    }

    [Fact]
    public void TheRowOfAPointEffectHoldsItsParamsAfterItsVolume()
    {
        using RenderTestRun run = CreateRun();
        VolumeEffects.Row row = CreateCameraRow(Dim, blendDistance: 0) with { Shader = Dim + 10 };

        CameraView? view = RenderCameraView(run, [], default, [row]);

        float[] words = run.Api.GetRows<float>(view?.PointEffects.Rows.Id ?? 0);
        int first = Marshal.SizeOf<GpuVolume>() / sizeof(float);
        Assert.Equal([0.25f, 0.25f, 0.25f, 1], words[first..(first + 4)]);
    }

    [Fact]
    public void AViewKeepsThe64VolumesOfTheHighestPriority()
    {
        using RenderTestRun run = CreateRun();
        // The world's feature sorts the rows by priority, with the highest last.
        VolumeEffects.Row[] rows = [.. Enumerable.Range(0, 66).Select(static i => CreateAmbianceRow(z: 100 + i))];

        CameraView? view = RenderCameraView(run, [], default, rows);

        GpuPointEffects kept = view?.PointEffects.FindRows(ViewPointEffects.AmbianceRows) ?? default;
        // The first number of the third row of a volume holds the place on the Z axis.
        float[] words = run.Api.GetRows<float>(kept.Rows.Id);
        Assert.Equal((64u, -102f), (kept.Count, words[11]));
    }

    [Fact]
    public void AViewWithTooManyVolumesWarnsOneTime()
    {
        using RenderTestRun run = CreateRun();
        VolumeEffects.Row[] rows = [.. Enumerable.Range(0, 66).Select(static i => CreateAmbianceRow(z: 100 + i))];
        VolumeEffects effects = Create(run);

        RenderCameraView(run, effects, new WorldEffects([], [.. rows]));
        RenderCameraView(run, effects, new WorldEffects([], [.. rows]));

        Assert.Single(run.Lines, static line => line.Contains("more than 64 volumes", StringComparison.Ordinal));
    }

    [Fact]
    public void VolumesWithNoPointEffectWriteNoImage()
    {
        using RenderTestRun run = CreateRun();
        VolumeEffects effects = Create(run);

        RenderVolumes(run, effects, new WorldEffects([], []));

        Assert.Empty(run.Api.Passes.GetNames());
    }

    [Fact]
    public void AnAmbianceInSightWritesTheAmbientLightButNotTheVisibility()
    {
        using RenderTestRun run = CreateRun();
        VolumeEffects effects = Create(run);

        RenderVolumes(run, effects, new WorldEffects([], [CreateAmbianceRow(z: 100)]));

        GpuPass pass = Assert.Single(run.Api.Passes, static pass => pass.Name == "Write surface volumes");
        WriteSurfaceVolumesConstants constants = run.Api.GetConstants<WriteSurfaceVolumesConstants>(pass);
        Assert.Equal(
            (true, false, false),
            (constants.EnvironmentVisibility.IsNone, constants.AmbientLight.IsNone, constants.AmbientFloor.IsNone)
        );
    }

    // A run with the two effect materials, and with the point effect that the gem itself reads.
    private static RenderTestRun CreateRun() =>
        new(
            [
                new TestAsset("Dim.effect", Dim, nameof(Material)),
                new TestAsset("Bright.effect", Bright, nameof(Material)),
                new TestAsset("SkyOcclusionEffect.slang", 30, nameof(Shader), Gem: "PostProcessing"),
            ],
            static gem => gem.Provides(static _ => new EffectImporter())
        );

    private static VolumeEffects Create(RenderTestRun run) => new(run.Materials, run.Compiler, run.Assets, run.Log);

    private static Color CreateGray(float value) => new(value, value, value);

    private static MaterialInstance CreateInstance(ulong material, float? tint = null) =>
        new()
        {
            Handle = new AssetHandle<Material>(material),
            Overrides = tint is { } value ? new MaterialOverrides { ["Tint"] = CreateGray(value) } : default,
        };

    // The effect of a box of 10 meters at the origin.
    private static VolumeEffects.Row CreateCameraRow(ulong material, float blendDistance) =>
        new(0, "Effect", 0, CreateBox(0, 10, blendDistance), CreateInstance(material), false, default);

    // The ambiance of a box of 2 meters on the axis of the view.
    private static VolumeEffects.Row CreateAmbianceRow(float z) =>
        new(ViewPointEffects.AmbianceRows, "Ambiance", 0, CreateBox(z, 2, 0), default, false, default);

    private static PostVolume CreateBox(float z, float size, float blendDistance) =>
        PostVolume.Create(
            new Volume { BlendDistance = blendDistance },
            new Transform { Position = new Vector3(0, 0, z), Scale = new Vector3(size) }
        ) ?? throw new InvalidOperationException("The box has no size.");

    // The view of a camera at the place. The effects are there from the first frame that their materials are.
    private static CameraView? RenderCameraView(
        RenderTestRun run,
        List<VolumeEffects.Row> cameraRows,
        Vector3 position = default,
        params VolumeEffects.Row[] pointRows
    )
    {
        MaterialInstance[] materials =
        [
            .. cameraRows.Concat(pointRows).Select(static row => row.Effect).Where(static effect => effect != default),
        ];
        run.UpdateUntil(() =>
        {
            run.UpdateMaterials(run.BeginFrame());
            run.Present();

            return materials.All(effect => run.Materials.TryGetParams(effect, out _, out _));
        });

        return RenderCameraView(run, Create(run), new WorldEffects(cameraRows, [.. pointRows]), position);
    }

    private static CameraView? RenderCameraView(
        RenderTestRun run,
        VolumeEffects effects,
        WorldEffects world,
        Vector3 position = default
    )
    {
        RenderView view = run.CreateView(new(64, 32), position);
        CameraView? camera = effects.RenderCameraView(run.BeginFrame(), run.Graph, new CameraViewInputs(view, world));
        run.Present();

        return camera;
    }

    private static void RenderVolumes(RenderTestRun run, VolumeEffects effects, WorldEffects world)
    {
        CameraView camera =
            RenderCameraView(run, effects, world) ?? throw new InvalidOperationException("There is no view.");
        effects.RenderVolumes(
            run.BeginFrame(),
            run.Graph,
            new VolumeSurfaceInputs(run.CreateGBuffer(camera.View), run.CreateWorld(), camera)
        );
        run.Present();
    }

    // The red of the effect of the material in the view, and its weight.
    private static (float Red, float Weight) GetEffect(CameraView? view, ulong material)
    {
        float weight = 0;
        Vector4 values = default;
        view?.CameraEffects.TryGet(new AssetHandle<Shader>(material + 10), out values, out weight);

        return (values.X, weight);
    }

    // Gives the material of the file its shader, and as its tint a gray of 0.25 for each count of its id.
    private sealed class EffectImporter : IAssetImporter<Material>
    {
        public int Version => 1;

        public ImmutableArray<string> Extensions { get; } = [".effect"];

        public Task<Result<Material>> ImportAsync(
            AssetFile file,
            IProgress<LoadProgress>? progress,
            CancellationToken cancel
        ) =>
            Task.FromResult(
                Result.Success(
                    new Material
                    {
                        Shader = new AssetHandle<Shader>(file.Id + 10),
                        Params = { ["Tint"] = CreateGray(file.Id * 0.25f) },
                    }
                )
            );
    }
}
