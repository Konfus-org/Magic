using System.Runtime.CompilerServices;
using Magic.Debugging;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.DeferredRendering;

/// <summary>
/// The deferred renderer: it makes the G-buffer of each of Core's views, draws the surfaces into it and lights them.
/// </summary>
/// <remarks>
/// It has three render features: the light rows, once a frame; and, for each of Core's views, the draw, which makes the
/// G-buffer and draws the prepass and the transparency's layers into it with the draws that the culling kept, and the
/// light, which lights what the prepass drew with the images and the records that other gems made, then lights the
/// transparency's layers over it. The shading draws the debug view that shows when it is a
/// <see cref="SurfaceDebugView"/>. The features run on the render thread.
/// </remarks>
internal sealed class Renderer
{
    /// <summary>
    /// What a frame lacks when the shader of a material's batch failed: the line of the failure banner.
    /// </summary>
    public const string MaterialNotDrawn = "A material was not drawn";

    private readonly LightShadowSettings _settings;

    private readonly Prepass _prepass;

    private readonly Lighting _lighting;

    private readonly Transparency _transparency;

    private readonly ShaderEntry _measureRoomLight;

    private readonly TargetLists _targetLists = new();

    // The rows of the world's lights, kept so that a frame makes no array.
    private GpuLight[] _lightRows = [];

    public Renderer(LightShadowSettings settings, Assets assets, Log log)
    {
        _settings = settings;
        ShaderEntry meshVertex = ShaderEntry.Create(assets, "Magic/Shading/Mesh", "DrawMeshVertex", ShaderStage.Vertex);
        _prepass = new Prepass(assets, meshVertex);
        _transparency = new Transparency(assets, meshVertex, log);
        _lighting = new Lighting(assets);
        _measureRoomLight = ShaderEntry.Create(assets, "DeferredRendering/RoomLight", "MeasureRoomLight");
    }

    /// <summary>
    /// The light rows feature, once a frame: a row for each point, spot and rect light of the world.
    /// </summary>
    public WorldLights? RenderLightRows(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        ReadOnlyMemory<GpuLight> rows = LightRows.Fill(ref _lightRows, world.Frame, _settings);

        // The buffer holds at least one row.
        long size = (long)Math.Max(rows.Length, 1) * Unsafe.SizeOf<GpuLight>();
        GpuBuffer buffer = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(DeferredRenderingResources.Lights, size)
        );
        graph.Upload(frame, buffer, rows.Span);

        return frame.LacksResource ? null : new WorldLights(buffer, rows);
    }

    /// <summary>
    /// The draw feature: the images of one of Core's views, at its size, and its prepass, which draws its surfaces into
    /// the G-buffer.
    /// </summary>
    public GBuffer? RenderSurfaces(in RenderFrame frame, RenderGraph graph, in SurfaceDrawInputs input)
    {
        RenderView view = input.View;
        TextureDescription target = new(
            DeferredRenderingResources.Normal,
            view.Size.Width,
            view.Size.Height,
            GpuFormat.A2B10G10R10Unorm,
            TextureUsages.ColorTarget | TextureUsages.Sampled
        );
        TextureDescription color = target with { Format = GpuFormat.R8G8B8A8Unorm };
        GpuTexture normal = graph.GetTexture(frame, target);
        GpuTexture motion = graph.GetTexture(
            frame,
            target with
            {
                Handle = DeferredRenderingResources.Motion,
                Format = GpuFormat.R16G16Sfloat,
            }
        );
        GpuTexture albedo = graph.GetTexture(frame, color with { Handle = DeferredRenderingResources.Albedo });
        GpuTexture metalness = graph.GetTexture(frame, color with { Handle = DeferredRenderingResources.Metalness });
        GpuTexture emissive = graph.GetTexture(
            frame,
            target with
            {
                Handle = DeferredRenderingResources.Emissive,
                Format = GpuFormat.R16G16B16A16Sfloat,
            }
        );
        GpuTexture final = graph.GetTexture(
            frame,
            target with
            {
                Handle = DeferredRenderingResources.Final,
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
            Metalness = metalness,
            Emissive = emissive,
            Final = final,
            FinalTargets = _targetLists.Get(frame.Index, [new GpuTarget { Texture = final }]),
            ClearedFinalTargets = _targetLists.Get(
                frame.Index,
                [new GpuTarget { Texture = final, Load = TargetLoad.Clear }]
            ),
            KeptSurfaceTargets = _targetLists.Get(
                frame.Index,
                GetSurfaceTargets(surfaces, normal, motion, albedo, metalness, emissive, TargetLoad.Keep)
            ),
            ClearedSurfaceTargets = _targetLists.Get(
                frame.Index,
                GetSurfaceTargets(surfaces, normal, motion, albedo, metalness, emissive, TargetLoad.Clear)
            ),
        };
        ShadingConstants row = CreateConstants(frame, view, input.World, input.Draws);
        GpuBuffer constants = _prepass.Draw(frame, graph, gbuffer, input.World, input.Draws, row);
        if (frame.LacksResource)
            return null;

        // The transmissive and transparent surfaces in front of the depth that the prepass drew, as layers.
        return _transparency.Draw(frame, graph, gbuffer with { Constants = constants }, input.World, input.Draws);
    }

    /// <summary>
    /// The light feature: the clusters and the lights of one view, the light of the surfaces that the prepass drew, and
    /// the transparency's layers over it.
    /// </summary>
    /// <remarks>
    /// While the shader of the light is not built, the lit picture is black and has no layers.
    /// </remarks>
    public Picture? RenderLight(in RenderFrame frame, RenderGraph graph, in LightInputs input)
    {
        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        Kept<GpuTexture> room = RoomLight.Get(frame, graph);
        GpuTexture roomLight = room.IsStale ? GpuTexture.None : room.Resource;
        ShadingConstants constants = CreateConstants(frame, view, input.World, input.Draws) with
        {
            RoomLight = roomLight,
        };
        LitSurfaces? lit = _lighting.Draw(frame, graph, input, constants, roomLight);
        if (lit is not { } surfaces)
            return null;

        if (surfaces.IsLit)
            _transparency.Compose(frame, graph, gbuffer, surfaces);

        // The room light of the next frame, from all that the shading drew.
        RoomLight.Measure(frame, graph, _measureRoomLight, view, gbuffer.Final, room.Resource);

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

    // The constants of the view that each pass of the shading reads; a pass sets its own fields over them.
    private static ShadingConstants CreateConstants(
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

    // The color targets of a pass that draws surfaces into the G-buffer: the targets of PrepassTargets of
    // DeferredRendering/GBuffer.slang, in its order.
    private static ReadOnlySpan<GpuTarget> GetSurfaceTargets(
        Span<GpuTarget> targets,
        GpuTexture normal,
        GpuTexture motion,
        GpuTexture albedo,
        GpuTexture metalness,
        GpuTexture emissive,
        TargetLoad load
    )
    {
        targets[0] = new GpuTarget { Texture = normal, Load = load };
        targets[1] = new GpuTarget { Texture = motion, Load = load };
        targets[2] = new GpuTarget { Texture = albedo, Load = load };
        targets[3] = new GpuTarget { Texture = metalness, Load = load };
        targets[4] = new GpuTarget { Texture = emissive, Load = load };

        return targets;
    }
}

/// <summary>
/// What the draw feature takes: one of Core's views, the world, and the draws that the culling kept.
/// </summary>
internal readonly record struct SurfaceDrawInputs(RenderView View, GpuWorld World, DrawLists Draws);

/// <summary>
/// What the light feature takes: the G-buffer of the view, which the draw feature drew, the world, its lights, the
/// draws that the culling kept, and the environment light and the reflection probes when gems make them.
/// </summary>
/// <remarks>
/// Other gems write the images that the shading reads (<see cref="SurfaceImages"/>).
/// </remarks>
internal readonly record struct LightInputs(
    GBuffer GBuffer,
    GpuWorld World,
    WorldLights Lights,
    DrawLists Draws,
    EnvironmentLight? Environment,
    ReflectionProbes? Probes
);
