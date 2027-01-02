using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.CascadedShadows;

/// <summary>
/// The shadow of the directional light, the sun or the moon, in each view.
/// </summary>
/// <remarks>
/// <para>
/// It makes the cascades of the sun, their maps, drawn with what the culling kept for each, and the sun's shadow at
/// each surface.
/// </para>
/// <para>
/// It has three render features for each view. The views feature makes the first <see cref="CasterViews"/>: the
/// cascades of the sun for the view. A gem that casts the shadows of other lights takes them and adds its views after
/// them. The culling keeps what each of them sees. The draw feature draws each cascade's list into its map, and makes
/// the <see cref="DrawnCascades"/>. The surfaces feature writes the sun's shadow at each surface into the renderer's
/// <see cref="SurfaceImages.DirectionalVisibility"/>, which a renderer's shading reads.
/// </para>
/// <para>
/// Each cascade has a depth texture of its own, not a tile of an atlas: the GPU provider sets the viewport to the
/// whole target, and an indirect draw sets no scissor, so a tile would need its own clip in the vertex stage and a
/// clamp in each sample. The heap makes the id of a texture as cheap to pass as a tile's place. Render thread.
/// </para>
/// <para>
/// The sun's cascades fit the depth of the opaque prepass. A transparent surface, such as glass, outside the box of
/// each cascade takes no shadow of the sun.
/// </para>
/// </remarks>
internal sealed class Renderer
{
    /// <summary>
    /// The count of the cascades of the sun's shadow, which <c>CascadedShadows/Cascades.slang</c> also holds.
    /// </summary>
    /// <remarks>
    /// It is <c>MAX_CASCADES_PER_LIGHT</c> of Bevy v0.20.1 (https://github.com/bevyengine/bevy). More cascades keep
    /// more texels near the camera.
    /// </remarks>
    public const int CascadeCount = 4;

    /// <summary>
    /// The debug view of the sun's cascades, which the surfaces feature draws over the base color that the shading
    /// draws for it.
    /// </summary>
    public static readonly DebugView CascadesView = new SurfaceDebugView(
        "CascadedShadows",
        "Cascades",
        "The sun's cascade that shadows each surface, a hue for each, as Bevy's cascade view.",
        SurfaceDebugView.Albedo,
        OutputMode.Display
    );

    // The pass that fits each cascade to its samples reads each pixel of the depth at this step, in each direction:
    // the twin of PARTITION_PIXEL_STEP in CascadedShadows/SetupCascades.slang.
    private const int DepthPixelStep = 2;

    // Texels along an edge of each far cascade's map, from FirstFarCascade on. A far cascade covers so
    // much ground that a large map adds texels where the eye cannot see them.
    private const int FarCascadeShadowMapSize = 512;

    // The first cascade, from 0, that has a map of FarCascadeShadowMapSize.
    private const int FirstFarCascade = 2;

    // How many times more texels an edge of the first cascade's map has than
    // CascadedShadowsSettings.DirectionalMapSize. The first cascade holds the surfaces nearest the
    // camera, where a texel of the map covers the most pixels: with the setting's texels, the edge of a sun patch on
    // a floor near the camera showed the texels as a comb of steps.
    private const int FirstCascadeMapGrowth = 2;

    // The first cascade, from 0, whose map the camera's view keeps across frames: the far cascades. A kept map draws
    // again in its turn, every other frame, and at once when it does not cover its view's fit of this frame or the sun
    // turned (KeepSunMaps in CascadedShadows/SetupCascades.slang). The maps of the first cascades follow
    // the camera in each frame, as the shadows near the camera need.
    private const int FirstKeptSunView = FirstFarCascade;

    private const int KeptSunViewCount = CascadeCount - FirstKeptSunView;

    // How many times wider than its view's fit a kept map is, so that it covers the fit while the camera moves. Its
    // map has as many times more texels along an edge, so that its texels keep their size.
    // The margin is Pesce's idea ("add a bit of space", from "Stable Cascaded Shadow Maps - Ideas", C0DE517E, 27 March
    // 2011, http://c0de517e.blogspot.com/2011/03/stable-cascaded-shadow-maps-ideas.html). Its size is Magic's own.
    private const float KeptMapGrowth = 1.25f;

    // The bytes of the fit of one kept map, the twin of KeptFit in CascadedShadows/SetupCascades.slang.
    private const int KeptFitBytes = 48;

    // The bytes of the fit of one view of the sun in this frame, the twin of SunViewFit in
    // CascadedShadows/SetupCascades.slang.
    private const int SunViewFitBytes = 32;

    // The bytes of the clears of the kept maps: the arguments of the one draw that clears a map, then a count of 0 or
    // 1 for each kept map.
    private const int KeptClearBytes = 16 + (KeptSunViewCount * sizeof(uint));

    // The matrix, the frustum and the texel size of each cascade for the culling: all zero, as the GPU writes the
    // cascades' own (CasterViews.GpuViews). Never written.
    private static readonly Matrix4x4[] _noMatrices = new Matrix4x4[CascadeCount];

    private static readonly GpuFrustum[] _noFrustums = new GpuFrustum[CascadeCount];

    private static readonly float[] _noTexelSizes = new float[CascadeCount];

    // The resources of each cascade, made once each, so that a frame formats no text.
    private static readonly ResourceHandle<GpuTexture>[] _maps = CreateHandles<GpuTexture>("Cascade shadow map");

    private static readonly ResourceHandle<GpuBuffer>[] _viewRows = CreateHandles<GpuBuffer>("Cascade view");

    private static readonly ResourceHandle<GpuBuffer>[] _drawConstants = CreateHandles<GpuBuffer>(
        "Cascade draw constants"
    );

    private readonly CascadedShadowsSettings _settings;

    private readonly CasterDepth _casterDepth;

    private readonly ShaderEntry _setupCascades;

    private readonly ShaderEntry _partitionBounds;

    private readonly ShaderEntry _tightenCascades;

    private readonly ShaderEntry _keepSunMaps;

    // The shaders that clear a kept map of the sun in a frame that draws it: a triangle over the whole map at the far
    // depth, 0.
    private readonly DrawShaders _clearKeptMap;

    private readonly ShaderEntry _sunShadows;

    private readonly ShaderEntry _screenSpaceShadow;

    private readonly DrawShaders _showCascades;

    // The cascades that each view fitted in this frame, by its index; none for a view with no shadow of the sun.
    private readonly Dictionary<int, FittedCascades> _fitted = [];

    public Renderer(CascadedShadowsSettings settings, Assets assets)
    {
        _settings = settings;
        _casterDepth = new CasterDepth(assets);
        _setupCascades = ShaderEntry.Create(assets, "CascadedShadows/SetupCascades", "SetupCascades");
        _partitionBounds = ShaderEntry.Create(assets, "CascadedShadows/SetupCascades", "ComputePartitionBounds");
        _tightenCascades = ShaderEntry.Create(assets, "CascadedShadows/SetupCascades", "TightenCascades");
        _keepSunMaps = ShaderEntry.Create(assets, "CascadedShadows/SetupCascades", "KeepSunMaps");
        _clearKeptMap = DrawShaders.CreateFullscreen(assets, "CascadedShadows/SetupCascades", "ClearKeptMapPixel") with
        {
            Depth = DepthMode.Always,
        };
        _sunShadows = ShaderEntry.Create(assets, "CascadedShadows/SunShadows", "WriteSunShadows");
        _screenSpaceShadow = ShaderEntry.Create(assets, "CascadedShadows/ScreenSpaceShadows", "WriteScreenSpaceShadow");
        _showCascades = DrawShaders.CreateFullscreen(assets, "CascadedShadows/SunShadows", "DrawCascadesPixel") with
        {
            Blend = BlendMode.Alpha,
        };
    }

    /// <summary>
    /// The views feature: the cascades of the sun for the view, as the first views that cast shadows.
    /// </summary>
    /// <returns>The views of the cascades: none with no sun, or before the passes that fit them are ready.</returns>
    public CasterViews? RenderCascadeViews(in RenderFrame frame, RenderGraph graph, in CascadeViewInputs input)
    {
        _fitted.Remove(frame.View);

        // With nothing that casts a shadow, the sun needs no map.
        if (
            !CasterDepth.HasCasters(input.World)
            || input.World.Sun is not { } sun
            || FitCascades(frame, graph, input.View, sun, input.Proxies.HasValue) is not { } cascades
        )
        {
            return default(CasterViews);
        }

        _fitted.Add(frame.View, cascades);

        // A kept map outlasts the camera's place, so the culling gives it no receiver mask: a surface that comes into
        // view finds its casters in the map. A capture view keeps no map, so each of its cascades gets the mask.
        return new CasterViews(
            _noMatrices,
            _noFrustums,
            _noTexelSizes,
            cascades.CullRows,
            CascadeCount,
            cascades.IsCapture ? CascadeCount : FirstKeptSunView
        );
    }

    /// <summary>
    /// The draw feature: each cascade's casters into its map, and the constants that the surfaces feature reads.
    /// </summary>
    public DrawnCascades? RenderCascades(in RenderFrame frame, RenderGraph graph, in CascadeDrawInputs input)
    {
        if (!_fitted.TryGetValue(frame.View, out FittedCascades cascades))
            return null;

        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);

        // The map of each cascade. A kept map whose pass waits for a shader is drawn again in the next frame, which
        // the render graph tells.
        _casterDepth.FindFailedShaders(frame, graph, input.World, input.Draws);
        CascadeConstants row = new()
        {
            Sampler = sampler,
            FittedViews = cascades.ShadingRows,
            FittedCount = CascadeCount,
        };

        // The surfaces feature reads the rows of the sun's views that the GPU wrote in this frame
        // (fetch_directional_shadow), so its pass waits for them, and each map.
        Span<Resource> reads = stackalloc Resource[CascadeCount + 1];
        reads[0] = cascades.ShadingRows;
        for (int i = 0; i < CascadeCount; i++)
        {
            if (!TryDrawCascade(frame, graph, input, cascades, i, out GpuTexture map))
                return null;

            row.Cascades[i] = map;
            reads[i + 1] = map;
        }

        GpuBuffer constants = graph.GetConstants(frame, CascadedShadowsResources.CascadeConstants, row);
        if (frame.LacksResource)
            return null;

        graph.Link(constants, reads);

        return new DrawnCascades(constants);
    }

    /// <summary>
    /// The surfaces feature: the sun's shadow at each surface of the view, into the image that the shading reads.
    /// </summary>
    /// <remarks>
    /// The shadow is that of the cascades and that in screen space. The feature runs when the world has a sun and its
    /// maps are drawn. It also draws the cascade view while its debug view shows.
    /// </remarks>
    public void RenderSunShadows(in RenderFrame frame, RenderGraph graph, in SunShadowSurfaceInputs input)
    {
        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        if (input.World.Sun is not { } sun || input.Maps is not { } drawn)
            return;

        if (!graph.IsReady(frame, _sunShadows))
            return;

        ImageRef directionalVisibility = graph.Write(frame, SurfaceImages.DirectionalVisibility, view.Size);
        GpuTexture screenSpace =
            _settings.ScreenSpace && graph.IsReady(frame, _screenSpaceShadow)
                ? ScreenSpaceShadows.Write(frame, graph, _screenSpaceShadow, gbuffer, sun.DirectionToLight)
                : GpuTexture.None;
        WriteSunShadowsConstants constants = new()
        {
            View = view.Row,
            Depth = gbuffer.Depth,
            Normal = gbuffer.Normal,
            Layers = gbuffer.Layers,
            Cascades = drawn.Constants,
            Sun = GpuDirectionalLight.Create(sun),
            DirectionalVisibility = directionalVisibility,
            ScreenSpaceShadow = screenSpace,
        };
        GpuBuffer buffer = graph.GetConstants(frame, CascadedShadowsResources.WriteSunShadowsConstants, constants);
        if (frame.LacksResource)
            return;

        graph
            .Compute("Write sun shadows", _sunShadows, new GpuConstants(buffer.Id), DeferredStage.Lighting)
            .Reads(buffer, view.Row, gbuffer.Depth, gbuffer.Normal, drawn.Constants)
            .Reads(gbuffer.Layers)
            .Reads(screenSpace)
            .Writes(directionalVisibility)
            .DispatchOver(view.Size.Width, view.Size.Height);

        if (frame.DebugView != CascadesView)
            return;

        // The color of the sun's cascade at each opaque surface, over the base color that the shading draws for the
        // debug view.
        graph
            .Draw(
                "Draw cascades",
                _showCascades,
                new GpuRenderTargets { Colors = gbuffer.FinalTargets },
                new GpuConstants(buffer.Id),
                DeferredStage.Resolve
            )
            .Reads(buffer, view.Row, gbuffer.Depth)
            .Reads(drawn.Constants)
            .DrawTriangle(new Rectangle(Point.Empty, view.Size));
    }

    // The resource of each cascade, named as prefix and the index of the cascade.
    private static ResourceHandle<T>[] CreateHandles<T>(string prefix)
        where T : struct
    {
        ResourceHandle<T>[] handles = new ResourceHandle<T>[CascadeCount];
        for (int i = 0; i < handles.Length; i++)
        {
            handles[i] = new ResourceHandle<T>($"{prefix} {i}");
        }

        return handles;
    }

    // The buffer of the view row of the indexth cascade of the feature's view. The passes that fit a
    // cascade write it, and the cascade's map draws with it.
    private static GpuBuffer GetViewRow(in RenderFrame frame, RenderGraph graph, int index) =>
        graph.GetBuffer(frame, new BufferDescription(_viewRows[index], Unsafe.SizeOf<GpuView>()));

    // The texels along an edge of the map of the indexth cascade, where mapSize is DirectionalMapSize. A kept map is
    // KeptMapGrowth times larger. The first cascade of a capture view has the setting's texels, without
    // the first cascade's growth: that growth is for the floor near the camera, and the picture of a capture view is
    // small.
    private static int GetSunMapSize(int mapSize, int index, bool isCapture, bool isKept)
    {
        if (isCapture)
            return GetCascadeSize(mapSize, Math.Max(index, 1));

        return isKept ? (int)(GetCascadeSize(mapSize, index) * KeptMapGrowth) : GetCascadeSize(mapSize, index);
    }

    // The texels along an edge of the map of the indexth cascade.
    private static int GetCascadeSize(int mapSize, int index) =>
        index switch
        {
            0 => mapSize * FirstCascadeMapGrowth,
            < FirstFarCascade => mapSize,
            _ => FarCascadeShadowMapSize,
        };

    // The buffers and the maps of the camera's kept maps of the sun, into row. A map that lacks
    // what it was drawn with, such as a new one, draws again in this frame, and so does each map when the fits that
    // they were drawn with are lost. hasProxies tells whether the culling of this frame has the
    // proxies of the meshes, which the maps draw with.
    private static void AddKeptSunMaps(
        in RenderFrame frame,
        RenderGraph graph,
        bool hasProxies,
        int mapSize,
        ref SetupCascadesConstants row
    )
    {
        Kept<GpuBuffer> keptFits = graph.GetKept(
            frame,
            new BufferDescription(CascadedShadowsResources.KeptSunFits, KeptSunViewCount * KeptFitBytes)
        );
        row.KeptFits = keptFits.Resource;
        row.ShadingRows = graph.GetBuffer(
            frame,
            new BufferDescription(CascadedShadowsResources.SunViews, CascadeCount * Unsafe.SizeOf<GpuCullView>())
        );
        row.Clears = graph.GetBuffer(
            frame,
            new BufferDescription(
                CascadedShadowsResources.KeptSunMapClears,
                KeptClearBytes,
                BufferUsages.Storage | BufferUsages.Indirect
            )
        );
        row.FirstKeptView = FirstKeptSunView;

        // A map drawn with the proxies, or without them, draws again in the first frame that changes it.
        for (int slot = 0; slot < KeptSunViewCount; slot++)
        {
            int index = FirstKeptSunView + slot;
            TextureDescription map = CasterDepth.CreateTargetDescription(
                _maps[index],
                GetSunMapSize(mapSize, index, false, true)
            );
            if (keptFits.IsStale || graph.GetKept(frame, map, hasProxies).IsStale)
                row.StaleKeptMaps |= 1u << slot;
        }
    }

    // The cascades of the sun for the view, which the GPU makes in CullStage.LightViewSetup: the static
    // split of Bevy's calculate_cascade_bounds, then each cascade fitted to the samples of this frame's whole
    // prepass that it holds, as the tight partition bounds of Sample Distribution Shadow Maps. The culling,
    // the maps and the surfaces feature read what it writes in the same frame, so a sudden move of the camera finds
    // every surface in a cascade. Before its passes are ready, it gives none, and the sun casts no shadow. The
    // camera's view keeps the maps from FirstKeptSunView on across frames
    // (AddKeptSunMaps). A capture view has its own cascades, fitted to its own depth, and keeps no map:
    // the camera's cascades hold only the surfaces that the camera sees. It has as many cascades as the camera, as
    // each view of Bevy has (build_directional_light_cascades, crates/bevy_light/src/cascade.rs, Bevy v0.20.1,
    // https://github.com/bevyengine/bevy): with one cascade, a face of a probe that saw far out of a window had texels
    // of more than a metre, and the biases of that size put a floor above its roof, into the sun.
    private FittedCascades? FitCascades(
        in RenderFrame frame,
        RenderGraph graph,
        in RenderView view,
        in Sun sun,
        bool hasProxies
    )
    {
        if (
            !graph.IsReady(frame, _setupCascades, _partitionBounds, _tightenCascades, _keepSunMaps)
            || !graph.IsReady(frame, _clearKeptMap.Vertex, _clearKeptMap.Pixel)
        )
        {
            return null;
        }

        bool isCapture = view.CaptureOf is not null;
        int mapSize = _settings.DirectionalMapSize;
        GpuBuffer fitted = graph.GetBuffer(
            frame,
            new BufferDescription(CascadedShadowsResources.FittedCascades, CascadeCount * Unsafe.SizeOf<GpuCullView>())
        );
        GpuBuffer fits = graph.GetBuffer(
            frame,
            new BufferDescription(CascadedShadowsResources.SunViewFits, CascadeCount * SunViewFitBytes)
        );
        GpuBuffer partitions = graph.GetBuffer(
            frame,
            new BufferDescription(CascadedShadowsResources.CascadePartitionBounds, CascadeCount * 6 * sizeof(uint))
        );

        SetupCascadesConstants row = new()
        {
            Fitted = fitted,
            Fits = fits,
            WorldFromView = view.Matrices.WorldFromView,
            DirectionToLight = sun.DirectionToLight,
            TanHalfFov = MathF.Tan(view.Matrices.VerticalFieldOfView / 2),
            AspectRatio = view.Size.Width / (float)view.Size.Height,
            MaxDistance = _settings.MaxDistance,
            CascadeCount = CascadeCount,
            Exposure = view.Exposure,
            FrameCount = view.FrameIndex,
            View = view.Row,
            Depth = view.Depth,
            Partitions = partitions,
            ShadowDepthBias = GpuDirectionalLight.DefaultShadowDepthBias,
            ShadowNormalBias = GpuDirectionalLight.DefaultShadowNormalBias,
            KeptMapGrowth = KeptMapGrowth,
        };
        Span<Resource> written = stackalloc Resource[CascadeCount + 2];
        written[0] = fitted;
        written[1] = fits;
        for (int i = 0; i < CascadeCount; i++)
        {
            // The same buffer as the one that the cascade's map draws with (TryDrawCascade).
            GpuBuffer viewRow = GetViewRow(frame, graph, i);
            written[i + 2] = viewRow;
            row.ViewRows[i] = viewRow;
            row.TextureSizes[i] = GetSunMapSize(mapSize, i, isCapture, false);
        }

        if (!isCapture)
            AddKeptSunMaps(frame, graph, hasProxies, mapSize, ref row);

        GpuBuffer setup = graph.GetConstants(frame, CascadedShadowsResources.SetupCascadesConstants, row);
        if (frame.LacksResource)
            return null;

        int steppedWidth = (view.Size.Width + DepthPixelStep - 1) / DepthPixelStep;
        int steppedHeight = (view.Size.Height + DepthPixelStep - 1) / DepthPixelStep;
        graph
            .Compute("Set up cascades", _setupCascades, new GpuConstants(setup.Id), CullStage.LightViewSetup)
            .Reads(setup)
            .Writes(written)
            .Writes(partitions)
            .Dispatch(1);
        graph
            .Compute("Compute partition bounds", _partitionBounds, new GpuConstants(setup.Id), CullStage.LightViewSetup)
            .Reads(setup, fitted, view.Row, view.Depth)
            .Writes(partitions)
            .DispatchOver(steppedWidth, steppedHeight);
        graph
            .Compute("Tighten cascades", _tightenCascades, new GpuConstants(setup.Id), CullStage.LightViewSetup)
            .Reads(setup, partitions)
            .Writes(written)
            .Dispatch(1);
        if (isCapture)
            return new FittedCascades(fitted, fitted, GpuBuffer.None, isCapture, hasProxies, mapSize);

        // The rows that the culling reads of a kept map, its view row and its clear, after the fit of this frame.
        written[1] = row.ShadingRows;
        graph
            .Compute("Keep sun maps", _keepSunMaps, new GpuConstants(setup.Id), CullStage.LightViewSetup)
            .Reads(setup, fits)
            .Writes(written)
            .Writes(row.KeptFits, row.Clears)
            .Dispatch(1);

        return new FittedCascades(fitted, row.ShadingRows, row.Clears, isCapture, hasProxies, mapSize);
    }

    // Draws the casters that the culling kept for the indexth cascade into its map, with
    // CasterDepth and the view row that the GPU wrote (FitCascades). A kept map carries
    // from frame to frame, and is cleared only in a frame that draws it.
    // Returns: False when the feature stops, because an ask of the feature failed.
    private bool TryDrawCascade(
        in RenderFrame frame,
        RenderGraph graph,
        in CascadeDrawInputs input,
        in FittedCascades cascades,
        int index,
        out GpuTexture map
    )
    {
        bool isKept = !cascades.IsCapture && index >= FirstKeptSunView;
        GpuWorld world = input.World;
        DrawLists draws = input.Draws;
        TextureDescription description = CasterDepth.CreateTargetDescription(
            _maps[index],
            GetSunMapSize(cascades.MapSize, index, cascades.IsCapture, isKept)
        );
        map = isKept
            ? graph.GetKept(frame, description, cascades.HasProxies).Resource
            : graph.GetTexture(frame, description);

        // The draws read the cascade as their view, and the world; the material's depth needs nothing else.
        GpuBuffer viewRow = GetViewRow(frame, graph, index);
        DrawConstants constants = new()
        {
            View = viewRow.Id,
            World = world.Constants.Id,
            InstanceSlots = draws.Slots.Id,
        };
        GpuBuffer drawConstants = graph.GetConstants(frame, _drawConstants[index], constants);
        if (frame.LacksResource)
            return false;

        // A kept map of the sun is cleared only in a frame that draws it, which the GPU tells with the count of the
        // clear (KeepSunMaps). In the other frames the culling skips its view, so it keeps its depth.
        if (isKept)
        {
            int slot = index - FirstKeptSunView;
            graph
                .Draw(
                    "Clear kept map",
                    _clearKeptMap,
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget { Texture = map, Load = TargetLoad.Keep },
                    },
                    new GpuConstants(drawConstants.Id),
                    CullStage.LightViews
                )
                .DrawIndirectCount(
                    cascades.KeptClears,
                    cascades.KeptClears,
                    [new IndirectRange(0, 16 + ((ulong)slot * sizeof(uint)), 1)]
                );
        }

        // The cascades are the first views that cast shadows, so their lists are the first.
        _casterDepth.Draw(
            graph,
            world,
            draws,
            DrawLists.FirstCasterList + index,
            map,
            drawConstants,
            viewRow,
            true,
            isKept
        );

        return true;
    }

    // The cascades that a view fitted in this frame, whose matrices are on the GPU. CullRows are the rows of the sun's
    // views that the culling reads. ShadingRows are those that the surfaces feature reads: the same ones, or in the
    // camera's view the rows that the kept maps were drawn with. KeptClears are the arguments and the counts of the
    // draws that clear the kept maps, none in a capture view, and HasProxies tells whether the kept maps draw with the
    // proxies, which they are made from. MapSize is the DirectionalMapSize that the cascades are fitted for: the setting
    // can change before the maps are drawn.
    private readonly record struct FittedCascades(
        GpuBuffer CullRows,
        GpuBuffer ShadingRows,
        GpuBuffer KeptClears,
        bool IsCapture,
        bool HasProxies,
        int MapSize
    );
}

/// <summary>
/// What the views feature takes: the view, the world, whose sun casts the shadow, and the proxies of the meshes.
/// </summary>
/// <remarks>
/// The culling of this frame gives the proxies to the kept maps of the sun.
/// </remarks>
internal readonly record struct CascadeViewInputs(RenderView View, GpuWorld World, MeshProxies? Proxies);

/// <summary>
/// What the draw feature takes: the world, and the draws that the culling kept for each view that casts shadows.
/// </summary>
internal readonly record struct CascadeDrawInputs(GpuWorld World, DrawLists Draws);

/// <summary>
/// What the surfaces feature takes: the G-buffer of the view, the world, and the maps of the cascades.
/// </summary>
/// <remarks>
/// The renderer drew the G-buffer. The maps are none when the draw feature drew none.
/// </remarks>
internal readonly record struct SunShadowSurfaceInputs(GBuffer GBuffer, GpuWorld World, DrawnCascades? Maps);
