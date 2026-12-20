using System.Drawing;
using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;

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
    : IRender<ViewsInputs, RenderViews>,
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
    /// The views step: finds the views of the frame, then adds the views that gems asked for.
    /// </summary>
    public RenderViews? Render(in RenderFrame frame, RenderGraph graph, in ViewsInputs input)
    {
        Size window = GetWindowSize();
        FindViews(input.World.Frame, window);
        if (input.Captures is { } captures)
            AddCaptureViews(captures.Views.Span);

        ForgetOtherCameras();

        return new RenderViews(_views.Count, window);
    }

    /// <summary>
    /// The view step: the depth and the row of one view.
    /// </summary>
    public RenderView? Render(in RenderFrame frame, RenderGraph graph, in ViewInputs input)
    {
        ViewTarget target = _views[frame.View];
        uint frameCount = input.World.FrameCount;
        // A capture view draws at its own size, with no jitter: nothing resolves it.
        bool isCapture = target.CaptureOf is not null;
        TemporalJitter? jitterInput = isCapture ? null : input.Jitter;
        float scale = isCapture ? 1 : jitterInput?.RenderScale ?? GetRenderScale(target.Size);
        Size size = new(
            Math.Max((int)MathF.Round(target.Size.Width * scale), 1),
            Math.Max((int)MathF.Round(target.Size.Height * scale), 1)
        );
        Vector2 jitter = jitterInput?.Offset ?? Vector2.Zero;
        float mipBias = jitterInput?.MipBias ?? 0;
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
        // The view has no frame before after a new size, a frame that did not draw it, a replaced world, a flush, and
        // when its index was another camera's, whose history the views step forgot.
        bool isReset = history.Size != size || !gpu.IsFrameBefore(history.Frame);
        ViewMatrices matrices = target.GetMatrices(size, jitter);
        ViewMotion motion = GetMotion(matrices, size);
        Matrix4x4.Invert(motion.ClipFromWorld, out Matrix4x4 worldFromClip);
        Matrix4x4.Invert(motion.ClipFromView, out Matrix4x4 viewFromClip);
        ViewMotion previous = isReset ? motion : history.Motion;
        // Bevy's Exposure::exposure: what the light is multiplied by at the EV100.
        float exposure = MathF.Pow(2, -settings.Ev100) / 1.2f;
        GpuView row = new()
        {
            ClipFromWorld = motion.ClipFromWorld,
            UnjitteredClipFromWorld = motion.UnjitteredClipFromWorld,
            WorldFromClip = worldFromClip,
            WorldFromView = matrices.WorldFromView,
            ViewFromWorld = matrices.ViewFromWorld,
            ClipFromView = motion.ClipFromView,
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
        _histories[frame.View] = new ViewHistory(size, target.Entity, isCapture, motion, gpu.Frame);
        GpuBuffer view = gpu.GetConstants(frame, "View", row);
        if (frame.LacksResource)
            return null;

        return new RenderView
        {
            Index = frame.View,
            Section = target.Section,
            RenderTexture = target.RenderTexture,
            Target = target.Target,
            Size = size,
            OutputSize = target.Size,
            Row = view,
            Depth = depth,
            Matrices = matrices,
            Exposure = exposure,
            FrameCount = frameCount,
            CaptureOf = target.CaptureOf,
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
    /// window, whose size is <paramref name="window"/>, the full window first, so a part of the window draws over it.
    /// With no camera for the window, one at the origin draws into it.
    /// </summary>
    private void FindViews(WorldFrame worldFrame, Size window)
    {
        _views.Clear();
        foreach ((Entity entity, Transform transform, Camera camera) in worldFrame.Cameras)
        {
            if (camera.Target.IsWindow)
                continue;

            (GpuTexture texture, TextureDescription description) = textures.GetRenderTarget(camera.Target.Texture);
            if (!texture.IsNone)
            {
                Size size = new(description.Width, description.Height);
                _views.Add(ViewTarget.OfCamera(entity, transform, camera, size, texture, default));
            }
        }

        int windowViews = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            foreach ((Entity entity, Transform transform, Camera camera) in worldFrame.Cameras)
            {
                if (!camera.Target.IsWindow || camera.Target.Section == ScreenSection.Full != (pass == 0))
                    continue;

                Rectangle section = camera.Target.GetWindowPart(window);
                _views.Add(ViewTarget.OfCamera(entity, transform, camera, section.Size, GpuTexture.None, section));
                windowViews++;
            }
        }

        if (windowViews == 0)
        {
            Rectangle full = new(Point.Empty, window);
            _views.Add(ViewTarget.OfCamera(default, new Transform(), new Camera(), window, GpuTexture.None, full));
        }
    }

    /// <summary>
    /// Adds each view that a gem asked for after the views of the cameras, so that the camera's view whose shadows it
    /// uses draws first. A view of a camera that the frame does not draw is left out, and so is a view whose camera's
    /// index was another camera's in the frame before: the gem asked for it at that camera.
    /// </summary>
    private void AddCaptureViews(ReadOnlySpan<CaptureView> captures)
    {
        int cameraViews = _views.Count;
        foreach (CaptureView capture in captures)
        {
            if (capture.OfView < 0 || capture.OfView >= cameraViews || capture.Size.IsEmpty)
                continue;

            ViewTarget owner = _views[capture.OfView];
            if (capture.OfView >= _histories.Count || _histories[capture.OfView].Entity != owner.Entity)
                continue;

            _views.Add(
                new ViewTarget(
                    owner.Entity,
                    capture.Position,
                    capture.Rotation,
                    capture.FieldOfView,
                    owner.Near,
                    capture.Size,
                    GpuTexture.None,
                    default,
                    default,
                    capture.OfView
                )
            );
        }
    }

    /// <summary>
    /// Forgets what is kept for each view whose index was another camera's in the last frame that drew it. The index
    /// of a view moves when a camera before it comes or goes, and the gems keep what they hold for a view by its index.
    /// </summary>
    private void ForgetOtherCameras()
    {
        for (int i = 0; i < _views.Count; i++)
        {
            if (i == _histories.Count)
                _histories.Add(default);

            ViewHistory history = _histories[i];
            if (history == default)
                continue;

            if (history.Entity == _views[i].Entity && history.IsCapture == (_views[i].CaptureOf is not null))
                continue;

            _histories[i] = default;
            gpu.Flush(i);
        }
    }

    /// <summary>
    /// The matrices that move with the jitter, and those that a view keeps for its next frame's motion.
    /// </summary>
    /// <remarks>
    /// The jitter moves the projection by its pixels, right and down for a positive offset. With row vectors, the third
    /// row multiplies the view z, which is the clip w: so this moves the NDC.
    /// </remarks>
    private static ViewMotion GetMotion(in ViewMatrices matrices, Size size)
    {
        Matrix4x4 clipFromView = matrices.ClipFromView;
        clipFromView.M31 += 2 * matrices.Jitter.X / size.Width;
        clipFromView.M32 -= 2 * matrices.Jitter.Y / size.Height;

        return new ViewMotion(
            matrices.ViewFromWorld,
            matrices.ViewFromWorld * clipFromView,
            matrices.ClipFromWorld,
            clipFromView
        );
    }

    /// <summary>
    /// A view of the frame as the views step found it: the entity of its camera, where it stands, how it is turned
    /// and its lens, the size it goes out at, its render texture or its part of the window, and for a capture view the
    /// camera's view whose shadows and light it uses. A capture view has the entity of that view's camera.
    /// </summary>
    /// <param name="FieldOfView">The vertical field of view, in degrees.</param>
    /// <param name="Target">The render texture asset of the camera, or none.</param>
    private readonly record struct ViewTarget(
        Entity Entity,
        Vector3 Position,
        Quaternion Rotation,
        float FieldOfView,
        float Near,
        Size Size,
        GpuTexture RenderTexture,
        Rectangle Section,
        Handle<RenderTexture> Target,
        int? CaptureOf = null
    )
    {
        public static ViewTarget OfCamera(
            Entity entity,
            Transform transform,
            Camera camera,
            Size size,
            GpuTexture renderTexture,
            Rectangle section
        ) =>
            new(
                entity,
                transform.Position,
                transform.Rotation,
                camera.FieldOfView,
                camera.Near,
                size,
                renderTexture,
                section,
                camera.Target.Texture
            );

        public ViewMatrices GetMatrices(Size size, Vector2 jitter)
        {
            // The camera looks along its +Z, without scale.
            Matrix4x4 worldFromView =
                Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Rotation)) * Matrix4x4.CreateTranslation(Position);
            Matrix4x4.Invert(worldFromView, out Matrix4x4 viewFromWorld);

            // Bevy's perspective_infinite_reverse_rh turned to Magic's left-handed space, with row vectors: depth is
            // 1 at the near plane and 0 at infinity.
            float fieldOfView = FieldOfView * (MathF.PI / 180);
            float f = 1 / MathF.Tan(fieldOfView * 0.5f);
            float aspect = size.Width / (float)size.Height;
            Matrix4x4 clipFromView = new(f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, 0, 1, 0, 0, Near, 0);

            return new ViewMatrices(
                viewFromWorld,
                worldFromView,
                clipFromView,
                viewFromWorld * clipFromView,
                Position,
                Near,
                fieldOfView,
                jitter
            );
        }
    }

    /// <summary>
    /// The matrices of a view that its next frame reads for the motion, with the jitter where the name has none.
    /// </summary>
    private readonly record struct ViewMotion(
        Matrix4x4 ViewFromWorld,
        Matrix4x4 ClipFromWorld,
        Matrix4x4 UnjitteredClipFromWorld,
        Matrix4x4 ClipFromView
    );

    /// <summary>
    /// What a view keeps from its last frame: its size, its camera, whether it was a capture view, its matrices for the
    /// motion, and the frame that it drew in, as <see cref="GpuResources.Frame"/> counts it.
    /// </summary>
    private readonly record struct ViewHistory(Size Size, Entity Entity, bool IsCapture, ViewMotion Motion, ulong Frame);
}

/// <summary>
/// What the views step takes: the frame's world, and the views that gems ask for.
/// </summary>
internal readonly record struct ViewsInputs(GpuWorld World, CaptureViews? Captures);

/// <summary>
/// What the view step takes: the frame's views and world, and the jitter that a gem that resolves asks for.
/// </summary>
internal readonly record struct ViewInputs(RenderViews Views, GpuWorld World, TemporalJitter? Jitter);
