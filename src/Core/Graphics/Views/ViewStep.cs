using System.Drawing;
using System.Numerics;
using Magic.Ecs.Components;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;

namespace Magic.Graphics.Views;

/// <summary>
/// Core's view step: it finds the views of the frame, and makes each view's targets and row for the renderers.
/// </summary>
/// <remarks>
/// It has two render steps: the views, once a frame, which finds the cameras in the world of the frame; and the view,
/// once for each view, which makes the <see cref="RenderView"/>. The steps run on the render thread. Core makes it when
/// a gem provides the GPU.
/// </remarks>
internal sealed class ViewStep(GpuResources gpu, GpuTextures textures, ViewSettings settings)
    : IRender<GpuWorld, RenderViews>,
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
    public RenderViews? Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        FindViews(world.Frame);

        return new RenderViews(_views.Count);
    }

    /// <summary>
    /// The view step: the depth and the row of one view.
    /// </summary>
    public RenderView? Render(in RenderFrame frame, RenderGraph graph, in ViewInputs input)
    {
        ViewTarget target = _views[frame.View];
        while (_histories.Count <= frame.View)
        {
            _histories.Add(default);
        }

        uint frameCount = input.World.FrameCount;
        float scale = input.Jitter?.RenderScale ?? GetRenderScale(target.Size);
        Size size = new(
            Math.Max((int)MathF.Round(target.Size.Width * scale), 1),
            Math.Max((int)MathF.Round(target.Size.Height * scale), 1)
        );
        Vector2 jitter = input.Jitter?.Offset ?? Vector2.Zero;
        float mipBias = input.Jitter?.MipBias ?? 0;
        GpuTexture depth = gpu.GetTransientTexture(
            frame,
            new TextureDescription(
                "Depth",
                size.Width,
                size.Height,
                GpuFormat.D32Sfloat,
                TextureUsages.DepthTarget | TextureUsages.Sampled | TextureUsages.CopySource
            )
        );
        if (frame.LacksResource)
            return null;

        ViewHistory history = _histories[frame.View];
        bool isReset = history.Size != size || input.World.IsNew || !history.Run.IsFrameBefore(frameCount);
        ViewMatrices matrices = target.GetMatrices(size, jitter);
        // The jitter moves the projection by its pixels, right and down for a positive offset. With row vectors, the
        // third row multiplies the view z, which is the clip w: so this moves the NDC.
        Matrix4x4 clipFromView = matrices.ClipFromView;
        clipFromView.M31 += 2 * jitter.X / size.Width;
        clipFromView.M32 -= 2 * jitter.Y / size.Height;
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
            new LastRun(frameCount)
        );
        ViewHistory previous = isReset ? current : history;
        // Bevy's Exposure::exposure: what the light is multiplied by at the EV100.
        float exposure = MathF.Pow(2, -settings.Ev100) / 1.2f;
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
            Frustum = GpuFrustum.FromClipFromWorld(unjitteredClipFromWorld),
            Jitter = jitter,
            MipBias = mipBias,
            FrameCount = frameCount,
        };
        _histories[frame.View] = current;
        GpuBuffer view = gpu.GetConstants(frame, "View", row);
        if (frame.LacksResource)
            return null;

        return new RenderView
        {
            Index = frame.View,
            Size = size,
            OutputSize = target.Size,
            Row = view,
            Depth = depth,
            Matrices = matrices,
            Exposure = exposure,
            IsReset = isReset,
            FrameCount = frameCount,
            RenderTexture = target.RenderTexture,
            Section = target.Section,
        };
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
    private void FindViews(WorldFrame worldFrame)
    {
        _views.Clear();
        Size window = GetWindowSize();
        foreach ((Transform transform, Camera camera) in worldFrame.Cameras)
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
        int halfWidth = window.Width / 2;
        int halfHeight = window.Height / 2;
        for (int pass = 0; pass < 2; pass++)
        {
            foreach ((Transform transform, Camera camera) in worldFrame.Cameras)
            {
                if (!camera.Target.IsWindow || camera.Target.Section == ScreenSection.Full != (pass == 0))
                    continue;

                // The pixels of the window that the camera's section covers.
                Rectangle section = camera.Target.Section switch
                {
                    ScreenSection.TopLeft => new Rectangle(0, 0, halfWidth, halfHeight),
                    ScreenSection.TopRight => new Rectangle(halfWidth, 0, window.Width - halfWidth, halfHeight),
                    ScreenSection.BottomLeft => new Rectangle(0, halfHeight, halfWidth, window.Height - halfHeight),
                    ScreenSection.BottomRight => new Rectangle(
                        halfWidth,
                        halfHeight,
                        window.Width - halfWidth,
                        window.Height - halfHeight
                    ),
                    ScreenSection.Top => new Rectangle(0, 0, window.Width, halfHeight),
                    ScreenSection.Bottom => new Rectangle(0, halfHeight, window.Width, window.Height - halfHeight),
                    ScreenSection.Left => new Rectangle(0, 0, halfWidth, window.Height),
                    ScreenSection.Right => new Rectangle(halfWidth, 0, window.Width - halfWidth, window.Height),
                    ScreenSection.Full => new Rectangle(Point.Empty, window),
                    _ => new Rectangle(Point.Empty, window),
                };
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
            // The camera looks along its +Z, without scale.
            Matrix4x4 worldFromCamera =
                Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Transform.Rotation))
                * Matrix4x4.CreateTranslation(Transform.Position);
            Matrix4x4.Invert(worldFromCamera, out Matrix4x4 viewFromWorld);
            Matrix4x4.Invert(viewFromWorld, out Matrix4x4 worldFromView);

            // Bevy's perspective_infinite_reverse_rh turned to Magic's left-handed space, with row vectors: depth is
            // 1 at the near plane and 0 at infinity.
            float fieldOfView = Camera.FieldOfView * (MathF.PI / 180);
            float f = 1 / MathF.Tan(fieldOfView * 0.5f);
            float aspect = size.Width / (float)size.Height;
            Matrix4x4 clipFromView = new(f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, 0, 1, 0, 0, Camera.Near, 0);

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
    /// What a view keeps from its last frame: its size, its matrices for the motion, and the frame it drew.
    /// </summary>
    private readonly record struct ViewHistory(
        Size Size,
        Matrix4x4 ViewFromWorld,
        Matrix4x4 ClipFromWorld,
        Matrix4x4 UnjitteredClipFromWorld,
        Matrix4x4 ClipFromView,
        LastRun Run
    );
}

/// <summary>
/// What the view step takes: the frame's views and world, and the jitter that a gem that resolves asks for.
/// </summary>
internal readonly record struct ViewInputs(RenderViews Views, GpuWorld World, TemporalJitter? Jitter);
