using System.Drawing;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.ShadowMaps;

/// <summary>
/// The pass that writes the shadows of the maps at the surfaces of a view into the renderer's
/// <see cref="SurfaceImages.DirectionalVisibility"/> and <see cref="SurfaceImages.LocalLightVisibility"/>. Render
/// thread.
/// </summary>
internal sealed class SurfaceShadows(Assets assets)
{
    private readonly ScreenSpaceShadows _screenSpaceShadows = new(assets);

    private readonly ShaderEntry _surfaceShadows = ShaderEntry.Create(
        assets,
        "ShadowMaps/SurfaceShadows",
        "WriteSurfaceShadows"
    );

    private readonly DrawShaders _cascades = DrawShaders.CreateFullscreen(
        assets,
        "ShadowMaps/SurfaceShadows",
        "DrawCascadesPixel"
    ) with
    {
        Blend = BlendMode.Alpha,
    };

    /// <summary>
    /// The indices of the lights that cast a shadow, kept so that a frame makes no new list.
    /// </summary>
    private readonly List<uint> _shadowed = [];

    /// <summary>
    /// Records the passes of the shadows at the surfaces of the view of <paramref name="input"/>, with the maps when
    /// they are drawn, and the cascade view when its debug view shows. The sun's shadow adds the screen-space shadow
    /// when <paramref name="isScreenSpaceOn"/>.
    /// </summary>
    public void Draw(in RenderFrame frame, RenderGraph graph, in SurfaceShadowInputs input, bool isScreenSpaceOn)
    {
        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        GpuWorld world = input.World;
        if (!graph.IsReady(frame, _surfaceShadows))
            return;

        int shadowedPoints = CollectShadowed(input.Lights.List.Span);
        bool hasSun = world.Sun is not null && input.Maps is not null;
        bool hasLocal = input.Maps is not null && _shadowed.Count > 0;
        if (!hasSun && !hasLocal)
            return;

        // The shader reads a row also when no light casts a shadow.
        GpuBuffer shadowed = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing("Shadowed lights", _shadowed.Count * sizeof(uint))
        );
        if (_shadowed.Count > 0)
            graph.Upload(shadowed, CollectionsMarshal.AsSpan(_shadowed));
        else
            graph.Upload(shadowed, [0u]);

        ImageRef directionalVisibility = hasSun
            ? graph.Write(SurfaceImages.DirectionalVisibility, view.Size)
            : ImageRef.None;
        ImageRef localLightVisibility = hasLocal
            ? graph.Write(SurfaceImages.LocalLightVisibility, view.Size)
            : ImageRef.None;
        GpuTexture screenSpace =
            hasSun && isScreenSpaceOn && world.Sun is { } light && graph.IsReady(frame, _screenSpaceShadows.Shader)
                ? _screenSpaceShadows.Draw(frame, graph, gbuffer, light.DirectionToLight)
                : GpuTexture.None;
        SurfaceShadowsConstants constants = new()
        {
            View = view.Row.Id,
            Depth = gbuffer.Depth.Id,
            Normal = gbuffer.Normal.Id,
            Layers = gbuffer.Layers.Id,
            Shadows = input.Maps?.Constants.Id ?? 0,
            Lights = input.Lights.Rows,
            ShadowedLights = shadowed,
            ShadowedPoints = (uint)shadowedPoints,
            ShadowedCount = (uint)_shadowed.Count,
            Sun = world.Sun is { } sun ? GpuDirectionalLight.From(sun) : default,
            DirectionalVisibility = directionalVisibility,
            LocalLightVisibility = localLightVisibility,
            ScreenSpaceShadow = screenSpace.Id,
        };
        GpuBuffer buffer = graph.GetConstants(frame, "Surface shadows constants", constants);
        if (frame.LacksResource)
            return;

        GpuBuffer maps = input.Maps?.Constants ?? GpuBuffer.None;
        graph
            .Compute("Shadows of the surfaces", _surfaceShadows, new GpuConstants(buffer.Id), DeferredStage.Lighting)
            .Reads(buffer, shadowed, view.Row, gbuffer.Depth, gbuffer.Normal, input.Lights.Rows)
            .Reads(maps)
            .Reads(gbuffer.Layers)
            .Reads(screenSpace)
            .Writes(directionalVisibility)
            .Writes(localLightVisibility)
            .DispatchOver(view.Size.Width, view.Size.Height);

        if (frame.DebugView == Renderer.CascadesView && world.Sun is not null)
            DrawCascades(graph, gbuffer, buffer, maps);
    }

    /// <summary>
    /// Collects the indices of the world's lights that cast a shadow into <see cref="_shadowed"/>, in the order of the
    /// world's lights: the points, the spots, then the rects. It returns how many of them are points.
    /// </summary>
    private int CollectShadowed(ReadOnlySpan<GpuLight> lights)
    {
        _shadowed.Clear();
        int points = 0;
        for (int i = 0; i < lights.Length; i++)
        {
            if (!lights[i].CastsShadows)
                continue;

            _shadowed.Add((uint)i);
            if (!lights[i].IsSpot && !lights[i].IsRect)
                points++;
        }

        return points;
    }

    /// <summary>
    /// Records the <c>ShadowMaps.Cascades</c> debug view: the colour of the sun's cascade at each opaque surface, over
    /// the base colour that the shading draws for the view.
    /// </summary>
    private void DrawCascades(RenderGraph graph, in GBuffer gbuffer, GpuBuffer constants, GpuBuffer maps)
    {
        RenderView view = gbuffer.View;
        GpuConstants header = new(constants.Id);
        graph
            .Draw(
                "Show cascades",
                _cascades,
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = gbuffer.Final }] },
                header,
                DeferredStage.Resolve
            )
            .Reads(constants, view.Row, gbuffer.Depth)
            .Reads(maps)
            .DrawTriangle(new Rectangle(Point.Empty, view.Size));
    }
}
