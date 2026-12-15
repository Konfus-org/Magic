using System.Drawing;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.ShadowMaps;

/// <summary>
/// The shadows at the surfaces of a view: Bevy's contact shadows of the directional light, and the pass that writes
/// the shadows of the maps and the contact shadows into the renderer's
/// <see cref="SurfaceImages.DirectionalVisibility"/> and <see cref="SurfaceImages.LocalLightVisibility"/>. Render
/// thread.
/// </summary>
internal sealed class SurfaceShadows(Assets assets, GpuResources gpu)
{
    private readonly ShaderEntry _contactShadows = ShaderEntry.Create(
        assets,
        "ShadowMaps/ContactShadows",
        "WriteContactShadows"
    );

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
    /// they are drawn, and the cascade view when its debug view shows.
    /// </summary>
    public void Draw(in RenderFrame frame, RenderGraph graph, in SurfaceShadowInputs input)
    {
        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        GpuWorld world = input.World;
        if (!gpu.IsReady(frame, _surfaceShadows))
            return;

        if (!TryDrawContactShadows(frame, graph, gbuffer, world.Sun, out GpuTexture contact))
            return;

        int shadowedPoints = CollectShadowed(input.Lights.List.Span);
        bool hasSun = world.Sun is not null && (input.Maps is not null || !contact.IsNone);
        bool hasLocal = input.Maps is not null && _shadowed.Count > 0;
        if (!hasSun && !hasLocal)
            return;

        // The shader reads a row also when no light casts a shadow.
        GpuBuffer shadowed = gpu.GetBuffer(
            frame,
            BufferDescription.CreateGrowing("Shadowed lights", _shadowed.Count * sizeof(uint))
        );
        if (_shadowed.Count > 0)
            gpu.Upload(shadowed, CollectionsMarshal.AsSpan(_shadowed));
        else
            gpu.Upload(shadowed, [0u]);

        ImageRef directionalVisibility = hasSun
            ? graph.Write(SurfaceImages.DirectionalVisibility, view.Size)
            : ImageRef.None;
        ImageRef localLightVisibility = hasLocal
            ? graph.Write(SurfaceImages.LocalLightVisibility, view.Size)
            : ImageRef.None;
        SurfaceShadowsConstants constants = new()
        {
            View = view.Row.Id,
            Depth = gbuffer.Depth.Id,
            Normal = gbuffer.Normal.Id,
            Layers = gbuffer.Layers.Id,
            Shadows = input.Maps?.Constants.Id ?? 0,
            ContactShadows = contact.Id,
            Lights = input.Lights.Rows,
            ShadowedLights = shadowed,
            ShadowedPoints = (uint)shadowedPoints,
            ShadowedCount = (uint)_shadowed.Count,
            Sun = world.Sun is { } sun ? GpuDirectionalLight.From(sun) : default,
            DirectionalVisibility = directionalVisibility,
            LocalLightVisibility = localLightVisibility,
        };
        GpuBuffer buffer = gpu.GetConstants(frame, "Surface shadows constants", constants);
        if (frame.LacksResource)
            return;

        GpuBuffer maps = input.Maps?.Constants ?? GpuBuffer.None;
        graph
            .Compute("Shadows of the surfaces", _surfaceShadows, new GpuConstants(buffer.Id), DeferredStage.Lighting)
            .Reads(buffer, shadowed, view.Row, gbuffer.Depth, gbuffer.Normal, input.Lights.Rows)
            .Reads(contact)
            .Reads(maps)
            .Reads(gbuffer.Layers)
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
    /// Records Bevy's contact shadows of the view's directional light into a mask, between the prepass and the
    /// surfaces' shadows: from each second pixel a short ray marches the prepass depth towards the light. None when
    /// there is no directional light, or the shader is not built yet.
    /// </summary>
    /// <returns>False when the step stops, because an ask of the step failed.</returns>
    private bool TryDrawContactShadows(
        in RenderFrame frame,
        RenderGraph graph,
        in GBuffer gbuffer,
        Sun? sun,
        out GpuTexture mask
    )
    {
        mask = GpuTexture.None;

        // While the shader builds, the surfaces get their other shadows. A shader that failed stops the step.
        if (sun is not { } light || gpu.GetState(_contactShadows) == GpuState.Loading)
            return true;

        if (!gpu.IsReady(frame, _contactShadows))
            return false;

        // The mask has half the view's size: the light and the depth of each second pixel.
        RenderView view = gbuffer.View;
        int width = (view.Size.Width + 1) / 2;
        int height = (view.Size.Height + 1) / 2;
        GpuTexture drawn = gpu.GetTransientTexture(
            frame,
            new TextureDescription("Contact shadows", width, height, GpuFormat.R16G16Sfloat)
        );
        ContactShadowsConstants row = new()
        {
            View = view.Row.Id,
            Depth = gbuffer.Depth.Id,
            DepthLinearSampler = gpu.GetSampler(frame, Samplers.LinearClamp).Id,
            DepthNearestSampler = gpu.GetSampler(frame, Samplers.NearestClamp).Id,
            Mask = drawn.Id,
            DirectionToLight = light.DirectionToLight,
        };
        GpuBuffer constants = gpu.GetConstants(frame, "Contact shadow constants", row);
        if (frame.LacksResource)
            return false;

        graph
            .Compute("Contact shadows", _contactShadows, new GpuConstants(constants.Id), DeferredStage.Lighting)
            .Reads(constants, view.Row, gbuffer.Depth)
            .Writes(drawn)
            .DispatchOver(width, height);
        mask = drawn;

        return true;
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
