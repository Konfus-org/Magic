using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.Graphics.Views;

/// <summary>
/// The twin of <c>GpuView</c> in <c>View/View.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuView
{
    public Matrix4x4 ClipFromWorld;
    public Matrix4x4 UnjitteredClipFromWorld;
    public Matrix4x4 WorldFromClip;
    public Matrix4x4 WorldFromView;
    public Matrix4x4 ViewFromWorld;
    public Matrix4x4 ClipFromView;
    public Matrix4x4 ViewFromClip;
    public Matrix4x4 PreviousViewFromWorld;
    public Matrix4x4 PreviousClipFromWorld;
    public Matrix4x4 PreviousUnjitteredClipFromWorld;
    public Matrix4x4 PreviousClipFromView;
    public Vector3 WorldPosition;
    public float Exposure;
    public Vector4 Viewport;
    public GpuFrustum Frustum;
    public Vector2 Jitter;
    public float MipBias;
    public uint FrameCount;

    /// <summary>
    /// The part of the output's size that the view draws at: 1 when nothing upscales the view.
    /// </summary>
    public float RenderScale;

    /// <summary>
    /// 1 for the view of a light, whose impostors show the view nearest the light; 0 for a camera, whose impostors
    /// show the one view next to the horizon.
    /// </summary>
    public uint IsLightView;

    /// <summary>
    /// The row of a view that does not move, such as a light's view: it has no motion, no jitter and no frustum.
    /// </summary>
    public static GpuView CreateStill(
        Matrix4x4 viewFromWorld,
        Matrix4x4 clipFromView,
        Matrix4x4 clipFromWorld,
        float size,
        float exposure,
        uint frameCount
    )
    {
        Matrix4x4.Invert(clipFromWorld, out Matrix4x4 worldFromClip);
        Matrix4x4.Invert(viewFromWorld, out Matrix4x4 worldFromView);
        Matrix4x4.Invert(clipFromView, out Matrix4x4 viewFromClip);

        return new GpuView
        {
            ClipFromWorld = clipFromWorld,
            UnjitteredClipFromWorld = clipFromWorld,
            WorldFromClip = worldFromClip,
            WorldFromView = worldFromView,
            ViewFromWorld = viewFromWorld,
            ClipFromView = clipFromView,
            ViewFromClip = viewFromClip,
            PreviousViewFromWorld = viewFromWorld,
            PreviousClipFromWorld = clipFromWorld,
            PreviousUnjitteredClipFromWorld = clipFromWorld,
            PreviousClipFromView = clipFromView,
            WorldPosition = worldFromView.Translation,
            Exposure = exposure,
            Viewport = new Vector4(0, 0, size, size),
            FrameCount = frameCount,
            RenderScale = 1,
            IsLightView = 1,
        };
    }
}
