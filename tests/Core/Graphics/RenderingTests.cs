using System.Collections.Immutable;
using System.Drawing;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Graphics;

/// <summary>
/// The frames that Core draws around the render steps of the gems: a view for each camera, the picture of each view in
/// the window, and the screenshots.
/// </summary>
/// <remarks>
/// A gem of the test paints each view, as a renderer does, and keeps the views that it got. The window has 64 by 32
/// pixels.
/// </remarks>
[Collection<ArchWorlds>]
public sealed class RenderingTests
{
    [Fact]
    public void EachCameraDrawsItsPartOfTheWindow()
    {
        Painter painter = new();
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
        Painter painter = new();
        using TestRun run = CreateRun(new FakeGraphicsApi { Window = new(64, 32) }, painter);

        Render(run);

        Assert.Equal(new Rectangle(0, 0, 64, 32), Assert.Single(painter.Views).Section);
    }

    [Fact]
    public void ThePictureOfAViewGoesToItsPartOfTheWindow()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        using TestRun run = CreateRun(api, new Painter());
        CreateCamera(run, default, ScreenSection.Right);

        Render(run);

        GpuCommand blit = Assert.Single(GetCommands(api, GpuCommandKind.BlitTexture));
        Assert.Equal((api.WindowTarget.Id, new Rectangle(32, 0, 32, 32)), (blit.Id2, GetPart(blit)));
    }

    [Fact]
    public void APictureOfAnotherShapeIsInTheMiddleOfTheWindow()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        using TestRun run = CreateRun(api, new Painter());
        UpscalingSettings upscaling = run.Get<UpscalingSettings>();
        upscaling.Enabled = true;
        upscaling.To = new Size(100, 100);

        Render(run);

        Assert.Equal(
            new Rectangle(16, 0, 32, 32),
            GetPart(Assert.Single(GetCommands(api, GpuCommandKind.BlitTexture)))
        );
    }

    [Fact]
    public void AStepOfTheExposureHalvesTheLight()
    {
        Painter painter = new();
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
        Painter painter = new();
        using TestRun run = CreateRun(api, painter);
        Entity camera = CreateCamera(run, new Vector3(1, 0, 0));
        Render(run);
        run.Get<World>().Set(camera, new Transform { Position = new Vector3(5, 0, 0) });

        Render(run);

        Matrix4x4.Invert(GetRow(api, painter.Views[1]).PreviousViewFromWorld, out Matrix4x4 before);
        Assert.Equal(new Vector3(1, 0, 0), before.Translation);
    }

    [Fact]
    public void AViewOfAnotherSizeHasNoFrameBefore()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        Painter painter = new();
        using TestRun run = CreateRun(api, painter);
        Entity camera = CreateCamera(run, new Vector3(1, 0, 0));
        Render(run);
        run.Get<World>().Set(camera, new Transform { Position = new Vector3(5, 0, 0) });
        api.Window = new(80, 40);

        Render(run);

        GpuView row = GetRow(api, painter.Views[1]);
        Assert.Equal(row.ViewFromWorld, row.PreviousViewFromWorld);
    }

    [Fact]
    public void AViewThatAGemAsksForIsDrawnButNotShown()
    {
        FakeGraphicsApi api = new() { Window = new(64, 32) };
        Painter painter = new()
        {
            Capture = new CaptureView(new Vector3(0, 9, 0), Quaternion.Identity, 90, new(16, 16), 0),
        };
        using TestRun run = CreateRun(api, painter);
        CreateCamera(run, default);
        // The gem asks at a camera that the frame before drew.
        Render(run);
        painter.Views.Clear();

        Render(run);

        Assert.Equal([null, 0], painter.Views.Select(static view => view.CaptureOf));
        Assert.Equal(new Vector3(0, 9, 0), painter.Views[1].Matrices.Position);
        Assert.Single(GetCommands(api, GpuCommandKind.BlitTexture));
    }

    [Fact]
    public void AnHdrScreenshotHoldsTheLightFromTheBottomRowUp()
    {
        FakeGraphicsApi api = new() { Window = new(1, 2) };
        using TestRun run = CreateRun(api, new Painter());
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
        using TestRun run = CreateRun(new FakeGraphicsApi { Window = new(1, 2) }, new Painter());
        run.Get<EventCoordinator>().Publish(new ScreenshotRequested("Shot.png"));
        ImmutableArray<ScreenshotFailed> failed = [];

        Render(run);

        run.UpdateUntil(() =>
        {
            failed = [.. failed, .. run.CreateNextFrame().Events.Get<ScreenshotFailed>()];

            return !failed.IsEmpty;
        });
        Assert.Equal([new ScreenshotFailed("Shot.png", "no gem that the project lists writes Textures.")], failed);
    }

    private static TestRun CreateRun(FakeGraphicsApi api, Painter painter)
    {
        TestRun run = new(
            ArchEcs.Registration.Register,
            gem => gem.Provides<IGraphicsApi>(_ => api).Provides<IShaderCompiler>(static _ => new FakeShaderCompiler()),
            gem =>
                gem.Provides(_ => painter)
                    .Render<Painter, GpuWorld, CaptureViews>(static part =>
                        (in RenderFrame _, RenderGraph _, in GpuWorld _) =>
                            part.Capture is { } capture ? new CaptureViews(new[] { capture }) : null
                    )
                    .Render<Painter, RenderView, Picture>(static part => part.Paint)
        );
        run.Get<UpscalingSettings>().Enabled = false;
        run.Get<ViewSettings>().Resolution = Size.Empty;

        return run;
    }

    private static Entity CreateCamera(TestRun run, Vector3 position, ScreenSection section = ScreenSection.Full) =>
        run.Get<World>()
            .Create([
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

    private static GpuView GetRow(FakeGraphicsApi api, RenderView view) => api.GetRows<GpuView>(view.Row.Id)[0];

    private static GpuCommand[] GetCommands(FakeGraphicsApi api, GpuCommandKind kind) =>
        [.. api.Passes.SelectMany(static pass => pass.Commands.ToArray()).Where(command => command.Kind == kind)];

    // The part of the target that a blit fills.
    private static Rectangle GetPart(GpuCommand blit) =>
        new(
            (int)(blit.Offset2 >> 32),
            (int)(blit.Offset2 & uint.MaxValue),
            (int)(blit.Size >> 32),
            (int)(blit.Size & uint.MaxValue)
        );

    // A gem that paints each view, and asks for one view more when the test sets it.
    private sealed class Painter
    {
        public List<RenderView> Views { get; } = [];

        public CaptureView? Capture { get; init; }

        public Picture? Paint(in RenderFrame frame, RenderGraph graph, in RenderView view)
        {
            Views.Add(view);
            GpuTexture lit = graph.GetTexture(
                frame,
                new TextureDescription(
                    new ResourceHandle<GpuTexture>("Lit"),
                    view.Size.Width,
                    view.Size.Height,
                    GpuFormat.R16G16B16A16Sfloat
                )
            );

            return new Picture(lit, view.Size);
        }
    }
}
