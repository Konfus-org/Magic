using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;

namespace Magic.ShadowMaps;

/// <summary>
/// The pass that writes the shadows of the maps of the point, spot and rect lights at the surfaces of a view into the
/// renderer's <see cref="SurfaceImages.LocalLightVisibility"/>. Render thread.
/// </summary>
internal sealed class SurfaceShadows(Assets assets)
{
    private readonly ShaderEntry _surfaceShadows = ShaderEntry.Create(
        assets,
        "ShadowMaps/SurfaceShadows",
        "WriteSurfaceShadows"
    );

    /// <summary>
    /// The indices of the lights that cast a shadow, kept so that a frame makes no new list.
    /// </summary>
    private readonly List<uint> _shadowed = [];

    /// <summary>
    /// Records the pass of the shadows of the lights at the surfaces of the view of <paramref name="input"/>, when a
    /// light casts a shadow and the maps are drawn.
    /// </summary>
    public void Draw(in RenderFrame frame, RenderGraph graph, in SurfaceShadowInputs input)
    {
        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        if (input.Maps is not { } maps || !graph.IsReady(frame, _surfaceShadows))
            return;

        int shadowedPoints = CollectShadowed(input.Lights.List.Span);
        if (_shadowed.Count == 0)
            return;

        GpuBuffer shadowed = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(ShadowMapsResources.ShadowedLights, _shadowed.Count * sizeof(uint))
        );
        graph.Upload(shadowed, CollectionsMarshal.AsSpan(_shadowed));
        ImageRef localLightVisibility = graph.Write(SurfaceImages.LocalLightVisibility, view.Size);
        SurfaceShadowsConstants constants = new()
        {
            View = view.Row.Id,
            Depth = gbuffer.Depth.Id,
            Normal = gbuffer.Normal.Id,
            Layers = gbuffer.Layers.Id,
            Shadows = maps.Constants.Id,
            Lights = input.Lights.Rows,
            ShadowedLights = shadowed,
            ShadowedPoints = (uint)shadowedPoints,
            ShadowedCount = (uint)_shadowed.Count,
            LocalLightVisibility = localLightVisibility,
        };
        GpuBuffer buffer = graph.GetConstants(frame, ShadowMapsResources.SurfaceShadowsConstants, constants);
        if (frame.LacksResource)
            return;

        graph
            .Compute("Shadows of the surfaces", _surfaceShadows, new GpuConstants(buffer.Id), DeferredStage.Lighting)
            .Reads(buffer, shadowed, view.Row, gbuffer.Depth, gbuffer.Normal, input.Lights.Rows)
            .Reads(maps.Constants)
            .Reads(gbuffer.Layers)
            .Writes(localLightVisibility)
            .DispatchOver(view.Size.Width, view.Size.Height);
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
}
