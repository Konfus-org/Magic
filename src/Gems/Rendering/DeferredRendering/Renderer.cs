using System.Runtime.CompilerServices;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.DeferredRendering;

/// <summary>
/// The deferred renderer: it makes the G-buffer of each of Core's views, draws the surfaces into it and lights them.
/// </summary>
/// <remarks>
/// It has three render steps: the light rows, once a frame; and, for each of Core's views, the draw, which makes the
/// G-buffer and draws the prepass and the transparency's layers into it with the draws that the culling kept, and the
/// light, which lights what the prepass drew with the images and the records that other gems made, then lights the
/// transparency's layers over it. The shading draws the debug view that shows when it is a
/// <see cref="SurfaceDebugView"/>. The steps run on the render thread.
/// </remarks>
public sealed class Renderer
    : IRender<GpuWorld, WorldLights>,
        IRender<DrawInputs, GBuffer>,
        IRender<LightInputs, Picture>
{
    /// <summary>
    /// What a frame lacks when the shader of a material's batch failed: the line of the failure banner.
    /// </summary>
    internal const string MaterialNotDrawn = "A material is not drawn";

    private readonly LightRows _lightRows;

    private readonly Prepass _prepass;

    private readonly Lighting _lighting;

    private readonly Transparency _transparency;

    private readonly RoomLight _roomLight;

    private readonly TargetLists _targetLists = new();

    internal Renderer(DeferredRenderingSettings settings, Assets assets)
    {
        _roomLight = new RoomLight(assets);
        _lightRows = new LightRows(settings);
        _transparency = new Transparency(assets);
        _prepass = new Prepass(assets);
        _lighting = new Lighting(assets);
    }

    /// <summary>
    /// The light rows step, once a frame: a row for each point, spot and rect light of the world.
    /// </summary>
    public WorldLights? Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        ReadOnlyMemory<GpuLight> rows = _lightRows.Fill(world.Frame);

        // The buffer holds at least one row.
        long size = (long)Math.Max(rows.Length, 1) * Unsafe.SizeOf<GpuLight>();
        GpuBuffer buffer = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(DeferredRenderingResources.Lights, size)
        );
        graph.Upload(buffer, rows.Span);

        return frame.LacksResource ? null : new WorldLights(buffer, rows);
    }

    /// <summary>
    /// The draw step: the images of one of Core's views, at its size, and its prepass, which draws its surfaces into
    /// the G-buffer.
    /// </summary>
    public GBuffer? Render(in RenderFrame frame, RenderGraph graph, in DrawInputs input)
    {
        RenderView view = input.View;
        TextureDescription target = new(
            DeferredRenderingResources.Normal,
            view.Size.Width,
            view.Size.Height,
            GpuFormat.A2B10G10R10Unorm,
            TextureUsages.ColorTarget | TextureUsages.Sampled
        );
        TextureDescription colour = target with { Format = GpuFormat.R8G8B8A8Unorm };
        GpuTexture normal = graph.GetTexture(frame, target);
        GpuTexture motion = graph.GetTexture(
            frame,
            target with
            {
                Id = DeferredRenderingResources.Motion,
                Format = GpuFormat.R16G16Sfloat,
            }
        );
        GpuTexture albedo = graph.GetTexture(frame, colour with { Id = DeferredRenderingResources.Albedo });
        GpuTexture metallic = graph.GetTexture(frame, colour with { Id = DeferredRenderingResources.Metallic });
        GpuTexture emission = graph.GetTexture(
            frame,
            target with
            {
                Id = DeferredRenderingResources.Emission,
                Format = GpuFormat.R16G16B16A16Sfloat,
            }
        );
        GpuTexture final = graph.GetTexture(
            frame,
            target with
            {
                Id = DeferredRenderingResources.Final,
                Format = GpuFormat.R16G16B16A16Sfloat,
                Usage = target.Usage | TextureUsages.Storage | TextureUsages.CopySource,
            }
        );
        // The lists of targets are kept from frame to frame, so that a frame makes none.
        Span<GpuTarget> surfaces = stackalloc GpuTarget[5];
        GBuffer gbuffer = new()
        {
            View = view,
            Normal = normal,
            Motion = motion,
            Albedo = albedo,
            Metallic = metallic,
            Emission = emission,
            Final = final,
            FinalTargets = _targetLists.Get(frame.Index, [new GpuTarget { Texture = final }]),
            ClearedFinalTargets = _targetLists.Get(
                frame.Index,
                [new GpuTarget { Texture = final, Load = TargetLoad.Clear }]
            ),
            KeptSurfaceTargets = _targetLists.Get(
                frame.Index,
                GBuffer.GetSurfaceTargets(surfaces, normal, motion, albedo, metallic, emission, TargetLoad.Keep)
            ),
            ClearedSurfaceTargets = _targetLists.Get(
                frame.Index,
                GBuffer.GetSurfaceTargets(surfaces, normal, motion, albedo, metallic, emission, TargetLoad.Clear)
            ),
        };
        ShadingConstants row = GetConstants(frame, view, input.World, input.Draws);
        GpuBuffer constants = _prepass.Draw(graph, frame, gbuffer, input.World, input.Draws, row);
        if (frame.LacksResource)
            return null;

        // The transmissive and transparent surfaces in front of the depth that the prepass drew, as layers.
        return _transparency.Draw(graph, frame, gbuffer with { Constants = constants }, input.World, input.Draws);
    }

    /// <summary>
    /// The light step: the clusters and the lights of one view, the light of the surfaces that the prepass drew, and
    /// the transparency's layers over it.
    /// </summary>
    /// <remarks>
    /// While the shader of the light is not built, the lit picture is black and has no layers.
    /// </remarks>
    public Picture? Render(in RenderFrame frame, RenderGraph graph, in LightInputs input)
    {
        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        Kept<GpuTexture> room = RoomLight.Get(frame, graph);
        GpuTexture roomLight = room.IsStale ? GpuTexture.None : room.Resource;
        ShadingConstants constants = GetConstants(frame, view, input.World, input.Draws) with
        {
            RoomLight = roomLight.Id,
        };
        LitSurfaces? lit = _lighting.Draw(frame, graph, input, constants, roomLight);
        if (lit is not { } surfaces)
            return null;

        // The frame leaves out the pass of the light and clears the lit picture. No layer is lit over that picture.
        DrawShaders light = _lighting.Shaders;
        if (graph.IsReady(frame, light.Vertex, light.Pixel))
            _transparency.Compose(frame, graph, gbuffer, surfaces);

        // The room light of the next frame, from all that the shading drew.
        _roomLight.Measure(frame, graph, view, gbuffer.Final);

        // A debug view of data shows as it is: the motion of the prepass, the layer count that the transparency drew
        // over the picture, or what the shading drew in place of the light. A debug view of light goes through the
        // post effects as the picture does.
        Picture picture = new(gbuffer.Final, view.Size);

        return frame.DebugView switch
        {
            SurfaceDebugView { Mode: { } mode } => picture with { Display = gbuffer.Final, Mode = mode },
            { } shown when shown == DeferredDebugViews.Motion => picture with
            {
                Display = gbuffer.Motion,
                Mode = OutputMode.Motion,
            },
            { } shown when shown == DeferredDebugViews.LayerCount => picture with
            {
                Display = gbuffer.Final,
                Mode = OutputMode.Display,
            },
            _ => picture,
        };
    }

    /// <summary>
    /// The constants of the view that each pass of the shading reads; a pass sets its own fields over them.
    /// </summary>
    private static ShadingConstants GetConstants(
        in RenderFrame frame,
        in RenderView view,
        in GpuWorld world,
        in DrawLists draws
    ) =>
        new()
        {
            Draw = new DrawConstants
            {
                View = view.Row.Id,
                World = world.Constants.Id,
                InstanceSlots = draws.Slots.Id,
            },
            DebugView = (frame.DebugView as SurfaceDebugView)?.ShaderView ?? 0,
            TimeSec = (float)frame.AppSec,
        };
}

/// <summary>
/// What the draw step takes: one of Core's views, the world, and the draws that the culling kept.
/// </summary>
public readonly record struct DrawInputs(RenderView View, GpuWorld World, DrawLists Draws);

/// <summary>
/// What the light step takes: the G-buffer of the view, which the draw step drew, the world, its lights, the draws
/// that the culling kept, and the environment light and the reflection probes when gems make them. Other gems write
/// the images that the shading reads (<see cref="SurfaceImages"/>).
/// </summary>
public readonly record struct LightInputs(
    GBuffer GBuffer,
    GpuWorld World,
    WorldLights Lights,
    DrawLists Draws,
    EnvironmentLight? Environment,
    ReflectionProbes? Probes
);
