using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs.Components;
using Magic.Utils;

namespace Magic.Graphics;

/// <summary>
/// Core's view step: it finds the views of the frame, and makes each view's targets and row for the renderers.
/// </summary>
/// <remarks>
/// It has two render steps: the views, once a frame, which finds the cameras in Core's scene; and the view, once for
/// each view, which makes the <see cref="RenderView"/>. The steps run on the render thread. Core makes it when a gem
/// provides the GPU.
/// </remarks>
internal sealed class ViewStep(IGraphicsApi gpu, GpuTextures textures, ViewSettings settings)
    : IRender<ViewSceneInputs, RenderViews>,
        IRender<ViewInputs, RenderView>
{
    /// <summary>
    /// The views of this frame, as the views step found them.
    /// </summary>
    private readonly List<ViewTarget> _views = [];

    /// <summary>
    /// What each view keeps from its last frame, by its index.
    /// </summary>
    private readonly List<ViewHistory> _histories = [];

    /// <summary>
    /// The views step: finds the views of the frame.
    /// </summary>
    public RenderViews? Render(in RenderFrame frame, RenderGraph graph, in ViewSceneInputs input)
    {
        FindViews(input.Scene.Frame);

        return new RenderViews(_views.Count);
    }

    /// <summary>
    /// The view step: the targets and the row of one view.
    /// </summary>
    public RenderView? Render(in RenderFrame frame, RenderGraph graph, in ViewInputs input)
    {
        ViewTarget target = _views[frame.View];
        while (_histories.Count <= frame.View)
        {
            _histories.Add(default);
        }

        uint frameCount = input.Scene.FrameCount;
        float scale = input.Jitter?.RenderScale ?? GetRenderScale(target.Size);
        Size size = new(
            Math.Max((int)MathF.Round(target.Size.Width * scale), 1),
            Math.Max((int)MathF.Round(target.Size.Height * scale), 1)
        );
        Vector2 jitter = input.Jitter?.Offset ?? Vector2.Zero;
        float mipBias = input.Jitter?.MipBias ?? 0;
        Result<(GpuTexture Depth, GpuTexture Color)> targets = GetTargets(frame.View, size);
        if (!targets.Ok)
        {
            frame.Fail(RenderFailure.Resource, "A view's targets were not made", targets.Error);

            return null;
        }

        ViewHistory history = _histories[frame.View];
        bool isReset = history.Size != size || input.Scene.IsWorldNew || history.FrameCount + 1 != frameCount;
        ViewMatrices matrices = target.GetMatrices(size, jitter);
        Matrix4x4 clipFromView = Views.Jitter(matrices.ClipFromView, jitter, size);
        Matrix4x4 clipFromWorld = matrices.ViewFromWorld * clipFromView;
        Matrix4x4 unjitteredClipFromWorld = matrices.ClipFromWorld;
        Matrix4x4.Invert(clipFromWorld, out Matrix4x4 worldFromClip);
        Matrix4x4.Invert(clipFromView, out Matrix4x4 viewFromClip);
        ViewHistory current = new(
            size,
            matrices.ViewFromWorld,
            clipFromWorld,
            unjitteredClipFromWorld,
            clipFromView,
            frameCount
        );
        ViewHistory previous = isReset ? current : history;
        float exposure = Views.GetExposure(settings.Ev100);
        GpuView row = new()
        {
            ClipFromWorld = clipFromWorld,
            UnjitteredClipFromWorld = unjitteredClipFromWorld,
            WorldFromClip = worldFromClip,
            WorldFromView = matrices.WorldFromView,
            ViewFromWorld = matrices.ViewFromWorld,
            ClipFromView = clipFromView,
            ViewFromClip = viewFromClip,
            PreviousViewFromWorld = previous.ViewFromWorld,
            PreviousClipFromWorld = previous.ClipFromWorld,
            PreviousUnjitteredClipFromWorld = previous.UnjitteredClipFromWorld,
            PreviousClipFromView = previous.ClipFromView,
            WorldPosition = matrices.Position,
            Exposure = exposure,
            Viewport = new Vector4(0, 0, size.Width, size.Height),
            Frustum = FrustumPlanes.FromClipFromWorld(unjitteredClipFromWorld),
            Jitter = jitter,
            MipBias = mipBias,
            FrameCount = frameCount,
        };
        _histories[frame.View] = current;
        Result<GpuBuffer> view = gpu.GetBuffer(new BufferDescription("View", Marshal.SizeOf<GpuView>()), frame.View);
        ReadOnlySpan<byte> rowBytes = MemoryMarshal.AsBytes(new ReadOnlySpan<GpuView>(in row));
        if (!view.Ok || !graph.Upload(view.Value, rowBytes))
        {
            frame.Fail(
                RenderFailure.Resource,
                "A view's row was not made",
                view.Ok ? "no room to upload." : view.Error
            );

            return null;
        }

        return new RenderView
        {
            Index = frame.View,
            Size = size,
            OutputSize = target.Size,
            Row = view.Value,
            Depth = targets.Value.Depth,
            Color = targets.Value.Color,
            Matrices = matrices,
            Exposure = exposure,
            IsReset = isReset,
            FrameCount = frameCount,
            RenderTexture = target.RenderTexture,
            Section = target.Section,
        };
    }

    /// <summary>
    /// The depth and the colour of a view at <paramref name="size"/>.
    /// </summary>
    private Result<(GpuTexture Depth, GpuTexture Color)> GetTargets(int view, Size size)
    {
        Result<GpuTexture> depth = gpu.GetTransientTexture(
            new TextureDescription(
                "Depth",
                size.Width,
                size.Height,
                GpuFormat.D32Sfloat,
                TextureUsages.DepthTarget | TextureUsages.Sampled | TextureUsages.CopySource
            ),
            view
        );
        Result<GpuTexture> color = gpu.GetTransientTexture(
            new TextureDescription(
                "Color",
                size.Width,
                size.Height,
                GpuFormat.R16G16B16A16Sfloat,
                TextureUsages.ColorTarget | TextureUsages.Sampled | TextureUsages.Storage | TextureUsages.CopySource
            ),
            view
        );
        Result found = Result.FindFailure(depth, color);
        if (!found.Ok)
            return Result.Failure(found.Error);

        return Result.Success((depth.Value, color.Value));
    }

    /// <summary>
    /// The size of the picture: the setting's, or the window's, or 1280 by 720 without a window.
    /// </summary>
    private Size GetWindowSize()
    {
        if (settings.Resolution.Width > 0 && settings.Resolution.Height > 0)
            return settings.Resolution;

        if (gpu.WindowTarget.IsNone)
            return new Size(1280, 720);

        TextureDescription window = gpu.GetDescription(gpu.WindowTarget);

        return new Size(window.Width, window.Height);
    }

    private float GetRenderScale(Size output)
    {
        if (settings.RenderScale > 0)
            return Math.Min(settings.RenderScale, 1);

        // At 0: the largest size that fits in 1920 by 1080.
        return Math.Min(1, Math.Min(1920f / output.Width, 1080f / output.Height));
    }

    /// <summary>
    /// Finds the views of the frame: each camera that draws into a render texture, then each that draws into the
    /// window, the full window first, so a part of the window draws over it. With no camera for the window, one at
    /// the origin draws into it.
    /// </summary>
    private void FindViews(SceneFrame scene)
    {
        _views.Clear();
        Size window = GetWindowSize();
        foreach ((Transform transform, Camera camera) in scene.Cameras)
        {
            if (camera.Target.IsWindow)
                continue;

            (GpuTexture texture, TextureDescription description) = textures.GetRenderTarget(camera.Target.Texture);
            if (!texture.IsNone)
                _views.Add(
                    new ViewTarget(transform, camera, new Size(description.Width, description.Height), texture, default)
                );
        }

        int windowViews = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            foreach ((Transform transform, Camera camera) in scene.Cameras)
            {
                if (!camera.Target.IsWindow || camera.Target.Section == ScreenSection.Full != (pass == 0))
                    continue;

                Rectangle section = Views.GetSection(camera.Target.Section, window);
                _views.Add(new ViewTarget(transform, camera, section.Size, GpuTexture.None, section));
                windowViews++;
            }
        }

        if (windowViews == 0)
        {
            _views.Add(
                new ViewTarget(
                    new Transform(),
                    new Camera(),
                    window,
                    GpuTexture.None,
                    new Rectangle(Point.Empty, window)
                )
            );
        }
    }

    /// <summary>
    /// A view of the frame as the views step found it: its camera, the size it goes out at, and its render texture or
    /// its part of the window.
    /// </summary>
    private readonly record struct ViewTarget(
        Transform Transform,
        Camera Camera,
        Size Size,
        GpuTexture RenderTexture,
        Rectangle Section
    )
    {
        public ViewMatrices GetMatrices(Size size, Vector2 jitter)
        {
            Matrix4x4 viewFromWorld = Views.CreateViewFromWorld(Transform);
            Matrix4x4.Invert(viewFromWorld, out Matrix4x4 worldFromView);
            float fieldOfView = Camera.FieldOfView * (MathF.PI / 180);
            Matrix4x4 clipFromView = Views.CreateProjection(fieldOfView, size.Width / (float)size.Height, Camera.Near);

            return new ViewMatrices(
                viewFromWorld,
                worldFromView,
                clipFromView,
                viewFromWorld * clipFromView,
                Transform.Position,
                Camera.Near,
                fieldOfView,
                jitter
            );
        }
    }

    /// <summary>
    /// What a view keeps from its last frame: its size, its matrices for the motion vectors, and the frame it drew.
    /// </summary>
    private readonly record struct ViewHistory(
        Size Size,
        Matrix4x4 ViewFromWorld,
        Matrix4x4 ClipFromWorld,
        Matrix4x4 UnjitteredClipFromWorld,
        Matrix4x4 ClipFromView,
        uint FrameCount
    );
}

/// <summary>
/// What the views step takes: Core's scene of the frame.
/// </summary>
internal readonly record struct ViewSceneInputs(GpuScene Scene);

/// <summary>
/// What the view step takes: the frame's views and scene, and the jitter that a gem that resolves asks for.
/// </summary>
internal readonly record struct ViewInputs(RenderViews Views, GpuScene Scene, TemporalJitter? Jitter);

/// <summary>
/// One view of the frame, which Core makes for each camera: its targets, its row and its matrices.
/// </summary>
/// <remarks>
/// The world draws at <see cref="Size"/>. The view's picture goes out at <see cref="OutputSize"/>, which a gem that
/// upscales takes it to. Its handles are good for the frame that it was made in.
/// </remarks>
public readonly record struct RenderView
{
    /// <summary>
    /// Which view it is, as <see cref="RenderFrame.View"/>.
    /// </summary>
    public required int Index { get; init; }

    public required Size Size { get; init; }

    public required Size OutputSize { get; init; }

    /// <summary>
    /// The view's row, as <c>Scene/View.slang</c>'s <c>GpuView</c>. Core writes each field before the point effects,
    /// and the renderer that has the point effects writes them.
    /// </summary>
    public required GpuBuffer Row { get; init; }

    /// <summary>
    /// The depth, reversed: 1 at the near plane and 0 at infinity. The renderer's prepass draws it.
    /// </summary>
    public required GpuTexture Depth { get; init; }

    /// <summary>
    /// The lit picture, HDR, with the camera's exposure. The renderer draws it.
    /// </summary>
    public required GpuTexture Color { get; init; }

    public required ViewMatrices Matrices { get; init; }

    /// <summary>
    /// The camera's exposure: what the light is multiplied by, as Bevy's <c>Exposure::exposure</c>.
    /// </summary>
    public required float Exposure { get; init; }

    /// <summary>
    /// Whether the view has no history: its first frame, or one after a cut, so what gems keep for it starts again.
    /// </summary>
    public required bool IsReset { get; init; }

    public required uint FrameCount { get; init; }

    /// <summary>
    /// The render texture that the view draws into, or none for a view of the window.
    /// </summary>
    public required GpuTexture RenderTexture { get; init; }

    /// <summary>
    /// The view's part of the window; empty for a view of a render texture.
    /// </summary>
    public required Rectangle Section { get; init; }
}
