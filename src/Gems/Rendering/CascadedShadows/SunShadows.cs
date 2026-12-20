using System.Drawing;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;

namespace Magic.CascadedShadows;

/// <summary>
/// The pass that writes the sun's shadow at the surfaces of a view into the renderer's
/// <see cref="SurfaceImages.DirectionalVisibility"/>: the shadow of its cascades, and its screen-space shadow. Render
/// thread.
/// </summary>
internal sealed class SunShadows(Assets assets)
{
    private readonly ScreenSpaceShadows _screenSpaceShadows = new(assets);

    private readonly ShaderEntry _sunShadows = ShaderEntry.Create(
        assets,
        "CascadedShadows/SunShadows",
        "WriteSunShadows"
    );

    private readonly DrawShaders _cascades = DrawShaders.CreateFullscreen(
        assets,
        "CascadedShadows/SunShadows",
        "DrawCascadesPixel"
    ) with
    {
        Blend = BlendMode.Alpha,
    };

    /// <summary>
    /// Records the pass of the sun's shadow at the surfaces of the view of <paramref name="input"/>, when the world
    /// has a sun and its maps are drawn, and the cascade view when its debug view shows. The pass adds the
    /// screen-space shadow when <paramref name="isScreenSpaceOn"/>.
    /// </summary>
    public void Draw(in RenderFrame frame, RenderGraph graph, in SunShadowInputs input, bool isScreenSpaceOn)
    {
        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        if (input.World.Sun is not { } sun || input.Maps is not { } drawn)
            return;

        if (!graph.IsReady(frame, _sunShadows))
            return;

        ImageRef directionalVisibility = graph.Write(SurfaceImages.DirectionalVisibility, view.Size);
        GpuTexture screenSpace =
            isScreenSpaceOn && graph.IsReady(frame, _screenSpaceShadows.Shader)
                ? _screenSpaceShadows.Draw(frame, graph, gbuffer, sun.DirectionToLight)
                : GpuTexture.None;
        SunShadowsConstants constants = new()
        {
            View = view.Row.Id,
            Depth = gbuffer.Depth.Id,
            Normal = gbuffer.Normal.Id,
            Layers = gbuffer.Layers.Id,
            Cascades = drawn.Constants.Id,
            Sun = GpuDirectionalLight.From(sun),
            DirectionalVisibility = directionalVisibility,
            ScreenSpaceShadow = screenSpace.Id,
        };
        GpuBuffer buffer = graph.GetConstants(frame, CascadedShadowsResources.SunShadowsConstants, constants);
        if (frame.LacksResource)
            return;

        graph
            .Compute("Sun shadows of the surfaces", _sunShadows, new GpuConstants(buffer.Id), DeferredStage.Lighting)
            .Reads(buffer, view.Row, gbuffer.Depth, gbuffer.Normal, drawn.Constants)
            .Reads(gbuffer.Layers)
            .Reads(screenSpace)
            .Writes(directionalVisibility)
            .DispatchOver(view.Size.Width, view.Size.Height);

        if (frame.DebugView == Renderer.CascadesView)
            DrawCascades(graph, gbuffer, buffer, drawn.Constants);
    }

    /// <summary>
    /// Records the <c>CascadedShadows.Cascades</c> debug view: the colour of the sun's cascade at each opaque surface,
    /// over the base colour that the shading draws for the view.
    /// </summary>
    private void DrawCascades(RenderGraph graph, in GBuffer gbuffer, GpuBuffer constants, GpuBuffer maps)
    {
        RenderView view = gbuffer.View;
        GpuConstants header = new(constants.Id);
        graph
            .Draw(
                "Show cascades",
                _cascades,
                new GpuRenderTargets { Colors = gbuffer.FinalTargets },
                header,
                DeferredStage.Resolve
            )
            .Reads(constants, view.Row, gbuffer.Depth)
            .Reads(maps)
            .DrawTriangle(new Rectangle(Point.Empty, view.Size));
    }
}
