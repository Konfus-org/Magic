using System.Linq;
using System.Numerics;
using Magic.DeferredRendering;
using Magic.Ecs;
using Magic.Graphics.Features;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.ProbeReflections.Tests;

/// <summary>
/// The reflections of the probes: a cube of the world around each probe that a view sees, one face drawn in each frame,
/// and the light of each cube for the surfaces in its box.
/// </summary>
/// <remarks>
/// The camera of each test is at the origin and looks along +Z. The first frame finds the probe, the 6 frames after it
/// draw the faces of its cube, and the last of them gives its light.
/// </remarks>
public sealed class RendererTests
{
    private const int FramesToLight = 7;

    [Fact]
    public void EachFrameDrawsTheNextFaceOfACube()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, 10));
        GpuWorld world = run.CreateWorld();
        List<Quaternion?> rotations = [];

        for (int i = 0; i < FramesToLight; i++)
        {
            rotations.Add(Render(run, renderer, world).Capture?.Rotation);
        }

        Assert.Equal(
            [
                null,
                .. Enumerable
                    .Range(0, CubeFaces.Count)
                    .Select(static face =>
                        (Quaternion?)Quaternion.CreateFromRotationMatrix(CubeFaces.GetRotation(face))
                    ),
            ],
            rotations
        );
    }

    [Fact]
    public void AProbeHasNoLightBeforeItsLastFace()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, 10));

        ReflectionProbes? probes = RenderFrames(run, renderer, run.CreateWorld(), FramesToLight - 1).Probes;

        Assert.Null(probes);
    }

    [Fact]
    public void AProbeLightsTheSurfacesAfterItsLastFace()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, 10));

        ReflectionProbes? probes = RenderFrames(run, renderer, run.CreateWorld(), FramesToLight).Probes;

        GpuReflectionProbe row = GetRows(run, probes)[0];
        Assert.Equal((new Vector3(0, 0, 10), false), (row.Center, row.Environment.IsNone));
    }

    [Fact]
    public void AProbeWithNoBoxToReflectReflectsTheBoxThatItLights()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, 10), new Reflection { Size = new Vector3(2, 4, 6) });

        ReflectionProbes? probes = RenderFrames(run, renderer, run.CreateWorld(), FramesToLight).Probes;

        Assert.Equal(new Vector3(1, 2, 3), GetRows(run, probes)[0].ReflectedHalfSize);
    }

    [Fact]
    public void AWholeCubeIsNotDrawnAgain()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, 10));
        GpuWorld world = run.CreateWorld();
        RenderFrames(run, renderer, world, FramesToLight);

        CaptureView? capture = Render(run, renderer, world).Capture;

        Assert.Null(capture);
    }

    [Fact]
    public void AProbeThatMovedDrawsItsCubeFromItsNewPlace()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        Entity probe = CreateProbe(run, new Vector3(0, 0, 10));
        GpuWorld world = run.CreateWorld();
        RenderFrames(run, renderer, world, FramesToLight);
        run.Get<World>().Entities.Set(probe, new Transform { Position = new Vector3(0, 1, 10) });

        CaptureView? capture = RenderFrames(run, renderer, world, 2).Capture;

        Assert.Equal(new Vector3(0, 1, 10), capture?.Position);
    }

    [Fact]
    public void ANewInstanceDrawsTheCubeAgain()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, 10));
        GpuWorld world = run.CreateWorld();
        RenderFrames(run, renderer, world, FramesToLight);

        CaptureView? capture = Render(run, renderer, world with { InstanceCount = 1 }).Capture;

        Assert.Equal(
            (new Vector3(0, 0, 10), Quaternion.CreateFromRotationMatrix(CubeFaces.GetRotation(0))),
            (capture?.Position, capture?.Rotation)
        );
    }

    [Fact]
    public void InstancesThatWereMadeAgainDrawTheCubeAgain()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, 10));
        GpuWorld world = run.CreateWorld();
        RenderFrames(run, renderer, world, FramesToLight);

        // A model, or the file of a material or a texture that the instances draw with, changed.
        CaptureView? capture = Render(run, renderer, world with { InstancesVersion = 1 }).Capture;

        Assert.Equal(Quaternion.CreateFromRotationMatrix(CubeFaces.GetRotation(0)), capture?.Rotation);
    }

    [Theory]
    [InlineData(0.01f, false)]
    [InlineData(0.1f, true)]
    public void ASunThatTurnedATexelDrawsTheCubeAgain(float radians, bool isDrawn)
    {
        using RenderTestRun run = CreateRun();
        // A texel of a face of 64 texels spans about 0.02 radians.
        Renderer renderer = Create(run, new ProbeReflectionsSettings { CubeFaceSize = 64 });
        CreateProbe(run, new Vector3(0, 0, 10));
        GpuWorld world = run.CreateWorld() with { Sun = CreateSun(0) };
        RenderFrames(run, renderer, world, FramesToLight);

        CaptureView? capture = Render(run, renderer, world with { Sun = CreateSun(radians) }).Capture;

        Assert.Equal(isDrawn, capture is not null);
    }

    [Fact]
    public void AProbeOutOfSightDrawsNoCube()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, -100));

        CaptureView? capture = RenderFrames(run, renderer, run.CreateWorld(), 3).Capture;

        Assert.Null(capture);
    }

    [Fact]
    public void TheNearestProbeIsTheFirstRow()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, 50));
        CreateProbe(run, new Vector3(0, 0, 10));

        ReflectionProbes? probes = RenderFrames(run, renderer, run.CreateWorld(), 1 + (2 * 6)).Probes;

        Assert.Equal([10f, 50f], GetRows(run, probes)[..2].Select(static row => row.Center.Z));
    }

    [Fact]
    public void AProbeThatLeftGivesNoLight()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        Entity probe = CreateProbe(run, new Vector3(0, 0, 10));
        GpuWorld world = run.CreateWorld();
        RenderFrames(run, renderer, world, FramesToLight);
        run.Get<World>().Entities.Destroy(probe);

        ReflectionProbes? probes = Render(run, renderer, world).Probes;

        Assert.Null(probes);
    }

    [Theory]
    [InlineData(100, 1, 128)]
    [InlineData(64, 0, 64)]
    [InlineData(64, 9, 256)]
    public void APictureOfAFaceHasItsSizeTimesTheSupersampling(int faceSize, int supersampling, int pictureSize)
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(
            run,
            new ProbeReflectionsSettings { CubeFaceSize = faceSize, Supersampling = supersampling }
        );
        CreateProbe(run, new Vector3(0, 0, 10));

        CaptureView? capture = RenderFrames(run, renderer, run.CreateWorld(), 2).Capture;

        Assert.Equal(pictureSize, capture?.Size.Width);
    }

    [Fact]
    public void ACubeThatTheGpuLostStartsAgain()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, 10));
        GpuWorld world = run.CreateWorld();
        RenderFrames(run, renderer, world, 4);
        run.Flush();

        CaptureView? capture = Render(run, renderer, world).Capture;

        Assert.Equal(Quaternion.CreateFromRotationMatrix(CubeFaces.GetRotation(0)), capture?.Rotation);
    }

    [Fact]
    public void ACaptureViewReflectsNoProbe()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, 10));
        RenderFrames(run, renderer, run.CreateWorld(), FramesToLight);
        RenderView view = run.CreateView(new(64, 32)) with { CaptureOf = 0 };

        ReflectionProbes? probes = renderer.RenderProbes(run.BeginFrame(), run.Graph, view);

        Assert.Null(probes);
    }

    [Fact]
    public void TheFacesViewShowsTheCubeOfTheNearestProbe()
    {
        using RenderTestRun run = CreateRun();
        Renderer renderer = Create(run);
        CreateProbe(run, new Vector3(0, 0, 10));
        RenderFrames(run, renderer, run.CreateWorld(), FramesToLight);
        Picture picture = new(run.CreateTexture("Lit", new(64, 32)), new(64, 32));

        Picture? shown = renderer.RenderFace(
            run.BeginFrame(debugView: Renderer.FacesView),
            run.Graph,
            new ProbeFaceInputs(run.CreateView(new(64, 32)), picture)
        );

        run.Present();
        Assert.True(Assert.Single(run.Api.Passes).Writes(shown?.Hdr ?? default));
    }

    private static RenderTestRun CreateRun() => new(FakeEcs.Register);

    private static Renderer Create(RenderTestRun run, ProbeReflectionsSettings? settings = null) =>
        new(settings ?? new ProbeReflectionsSettings(), run.Assets, run.Get<IEcs>());

    private static Entity CreateProbe(RenderTestRun run, Vector3 position, Reflection? reflection = null) =>
        run.Get<World>()
            .Entities.Create([
                new Transform { Position = position },
                reflection ?? new Reflection { Size = new Vector3(4) },
            ]);

    private static Sun CreateSun(float radians) =>
        new(new Vector3(MathF.Sin(radians), MathF.Cos(radians), 0), Vector3.One, 0.01f, DirectionalLightMode.Sun);

    // Runs frames, and gives what the last of them gave.
    private static (CaptureView? Capture, ReflectionProbes? Probes) RenderFrames(
        RenderTestRun run,
        Renderer renderer,
        in GpuWorld world,
        int count
    )
    {
        (CaptureView? Capture, ReflectionProbes? Probes) last = default;
        for (int i = 0; i < count; i++)
        {
            last = Render(run, renderer, world);
        }

        return last;
    }

    // Runs the features of a frame in the order of the engine: the capture view, whose picture goes into the cube, and
    // then the view of the camera.
    private static (CaptureView? Capture, ReflectionProbes? Probes) Render(
        RenderTestRun run,
        Renderer renderer,
        in GpuWorld world
    )
    {
        renderer.Publish();
        RenderFrame frame = run.BeginFrame();
        CaptureViews? captures = renderer.RenderCaptures(frame.ForAllViews(), run.Graph, world);
        CaptureView? capture = captures is { } asked ? asked.Views.Span[0] : null;
        if (capture is { } face)
        {
            RenderView captureView = run.CreateView(face.Size, face.Position, 1) with { CaptureOf = 0 };
            Picture picture = new(run.CreateTexture("Face", face.Size), face.Size);
            renderer.RenderFace(frame.ForView(1), run.Graph, new ProbeFaceInputs(captureView, picture));
        }

        ReflectionProbes? probes = renderer.RenderProbes(frame, run.Graph, run.CreateView(new(64, 32)));
        run.Present();

        return (capture, probes);
    }

    private static GpuReflectionProbe[] GetRows(RenderTestRun run, ReflectionProbes? probes) =>
        run.Api.GetRows<GpuReflectionProbe>(probes?.Constants.Id ?? 0);
}
