using Magic.Graphics;
using Magic.Media;
using Magic.Utils;

namespace Magic.DeferredRendering;

/// <summary>
/// The deferred renderer: it makes the G-buffer of each of Core's views, draws the surfaces into it and lights them.
/// </summary>
/// <remarks>
/// It has three render steps, once for each of Core's views: the view, which makes the G-buffer; the draw, which draws
/// the prepass into it with the draws that the culling kept; and the light, which lights what the prepass drew with the
/// images and the records that other gems made, then lights the transparency's layers over it. The shading draws the
/// debug view that shows when it has a <see cref="DebugView.Surface"/>. The steps run on the render thread.
/// </remarks>
public sealed class Renderer
    : IRender<DeferredViewInputs, GBuffer>,
        IRender<SurfaceInputs, DrawnSurfaces>,
        IRender<LightInputs, LitPicture>
{
    private readonly IGraphicsApi _gpu;

    private readonly Prepass _prepass;

    private readonly Lighting _lighting;

    private readonly Transparency _transparency;

    internal Renderer(DeferredRenderingSettings settings, IGraphicsApi gpu, Assets assets)
    {
        _gpu = gpu;
        _transparency = new Transparency(assets, gpu);
        _prepass = new Prepass(assets, gpu, _transparency);
        _lighting = new Lighting(assets, gpu, settings);
    }

    /// <summary>
    /// The view step: the G-buffer of one of Core's views, at its size.
    /// </summary>
    public GBuffer? Render(in RenderFrame frame, RenderGraph graph, in DeferredViewInputs input)
    {
        RenderView view = input.View;
        Result<GpuTexture> normals = GetTarget("Normals", GpuFormat.A2B10G10R10Unorm);
        Result<GpuTexture> motion = GetTarget("Motion", GpuFormat.R16G16Sfloat);
        Result<GpuTexture> deferredBase = GetTarget("Deferred base", GpuFormat.R8G8B8A8Unorm);
        Result<GpuTexture> deferredProperties = GetTarget("Deferred properties", GpuFormat.R8G8B8A8Unorm);
        Result found = Result.FindFailure(normals, motion, deferredBase, deferredProperties);
        if (!found.Ok)
        {
            frame.Fail(RenderFailure.Resource, "A view's G-buffer was not made", found.Error);

            return null;
        }

        return new GBuffer
        {
            View = view,
            Normals = normals.Value,
            Motion = motion.Value,
            SurfaceBase = deferredBase.Value,
            SurfaceProperties = deferredProperties.Value,
        };

        Result<GpuTexture> GetTarget(string name, GpuFormat format) =>
            _gpu.GetTransientTexture(
                new TextureDescription(
                    name,
                    view.Size.Width,
                    view.Size.Height,
                    format,
                    TextureUsages.ColorTarget | TextureUsages.Sampled
                ),
                view.Index
            );
    }

    /// <summary>
    /// The draw step: the prepass of one view, which draws its surfaces into the G-buffer.
    /// </summary>
    public DrawnSurfaces? Render(in RenderFrame frame, RenderGraph graph, in SurfaceInputs input)
    {
        RenderView view = input.GBuffer.View;
        Result<GpuBuffer> drawn = _prepass.Draw(
            graph,
            input.GBuffer,
            input.Scene,
            input.Draws,
            GetConstants(frame, view, input.Scene, input.Draws),
            DeferredDebugViews.IsLayerCount(frame.DebugView)
        );
        if (!drawn.Ok)
        {
            frame.Fail(RenderFailure.Pass, "A view's surfaces are not drawn", drawn.Error);

            return null;
        }

        return new DrawnSurfaces(drawn.Value, _transparency.GetLayers(view.Index));
    }

    /// <summary>
    /// The light step: the clusters and the lights of one view, the light of the surfaces that the prepass drew, and
    /// the transparency's layers over it.
    /// </summary>
    public LitPicture? Render(in RenderFrame frame, RenderGraph graph, in LightInputs input)
    {
        RenderView view = input.GBuffer.View;
        Result<LitSurfaces> lit = _lighting.Draw(graph, input, GetConstants(frame, view, input.Scene, input.Draws));
        if (!lit.Ok)
        {
            frame.Fail(RenderFailure.Pass, "A view's surfaces are not lit", lit.Error);

            return null;
        }

        Result composed = _transparency.Compose(graph, view, lit.Value);
        if (!composed.Ok)
            frame.Fail(RenderFailure.Pass, "A view's transparent layers are not drawn", composed.Error);

        return new LitPicture(view.Color);
    }

    /// <summary>
    /// The constants of the view that each pass of the shading reads; a pass sets its own fields over them.
    /// </summary>
    private static DrawConstants GetConstants(
        in RenderFrame frame,
        in RenderView view,
        in GpuScene scene,
        in DrawLists draws
    ) =>
        new()
        {
            View = view.Row.Id,
            Scene = scene.Constants.Id,
            DebugView = frame.DebugView?.Surface?.ShaderView ?? 0,
            FrameCount = view.FrameCount,
            TimeSec = (float)frame.AppSec,
            InstanceSlots = draws.Slots.Id,
        };
}

/// <summary>
/// What the view step takes: one of Core's views.
/// </summary>
public readonly record struct DeferredViewInputs(RenderView View);

/// <summary>
/// What the draw step takes: the G-buffer of the view, the scene, and the draws that the culling kept.
/// </summary>
public readonly record struct SurfaceInputs(GBuffer GBuffer, GpuScene Scene, DrawLists Draws);

/// <summary>
/// What the light step takes: the G-buffer of the view, the scene, the draws that the culling kept, the surfaces that
/// the draw step drew, and the environment light and the adapted exposure when a gem makes them. Other gems write the images
/// that the shading reads (<see cref="SurfaceImages"/>).
/// </summary>
public readonly record struct LightInputs(
    GBuffer GBuffer,
    GpuScene Scene,
    DrawLists Draws,
    DrawnSurfaces Surfaces,
    EnvironmentLight? Environment,
    AdaptedExposure? Exposure
);
