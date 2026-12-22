using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.CascadedShadows;

/// <summary>
/// The shadow of the directional light, the sun or the moon, in each view: the cascades of the sun, their maps, drawn
/// with what the culling kept for each, and the sun's shadow at each surface.
/// </summary>
/// <remarks>
/// <para>
/// It has three render steps for each view. The views step makes the first <see cref="CasterViews"/>: the cascades of
/// the sun for the view. A gem that casts the shadows of other lights takes them and adds its views after them. The
/// culling keeps what each of them sees. The draw step draws each cascade's list into its map, and makes the
/// <see cref="DrawnCascades"/>. The surfaces step writes the sun's shadow at each surface into the renderer's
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
public sealed class Renderer
    : IRender<CascadeInputs, CasterViews>,
        IRender<CascadeDrawInputs, DrawnCascades>,
        IRenderFrom<SunShadowInputs>
{
    /// <summary>
    /// The cascades of the sun's shadow, as many as Bevy's <c>MAX_CASCADES_PER_LIGHT</c>, which
    /// <c>CascadedShadows/Cascades.slang</c> holds. More cascades keep more texels near the camera.
    /// </summary>
    internal const int CascadeCount = 4;

    /// <summary>
    /// The debug view of the sun's cascades, which the surfaces step draws over the base colour that the shading draws
    /// for it.
    /// </summary>
    internal static readonly DebugView CascadesView = new SurfaceDebugView(
        "CascadedShadows",
        "Cascades",
        "The sun's cascade that shadows each surface, a hue for each, as Bevy's cascade view.",
        SurfaceDebugView.Albedo,
        OutputMode.Display
    );

    /// <summary>
    /// The debug view of <see cref="SurfaceImages.DirectionalVisibility"/>, which the shading draws.
    /// </summary>
    internal static readonly DebugView SunVisibilityView = new SurfaceDebugView(
        "CascadedShadows",
        "SunVisibility",
        "The part of the sun's or the moon's light that its shadow map leaves at each surface, from 0 to 1.",
        SurfaceDebugView.DirectionalVisibility,
        OutputMode.RawValue
    );

    /// <summary>
    /// The pass that fits each cascade to its samples reads each pixel of the depth at this step, in each direction:
    /// the twin of <c>PARTITION_PIXEL_STEP</c> in SetupCascades.slang.
    /// </summary>
    private const int DepthPixelStep = 2;

    /// <summary>
    /// Texels along an edge of each far cascade's map, from <see cref="FirstFarCascade"/> on. A far cascade covers so
    /// much ground that a large map adds texels where the eye cannot see them.
    /// </summary>
    private const int FarCascadeShadowMapSize = 512;

    /// <summary>
    /// The first cascade, from 0, that has a map of <see cref="FarCascadeShadowMapSize"/>.
    /// </summary>
    private const int FirstFarCascade = 2;

    /// <summary>
    /// How many times more texels an edge of the first cascade's map has than
    /// <see cref="CascadedShadowsSettings.DirectionalMapSize"/>. The first cascade holds the surfaces nearest the
    /// camera, where a texel of the map covers the most pixels: with the setting's texels, the edge of a sun patch on
    /// a floor near the camera showed the texels as a comb of steps.
    /// </summary>
    private const int FirstCascadeMapGrowth = 2;

    /// <summary>
    /// The first cascade, from 0, whose map the camera's view keeps across frames: the far cascades. A kept map draws
    /// again in its turn, every other frame, and at once when it does not cover its view's fit of this frame or the sun
    /// turned (<c>KeepSunMaps</c> in <c>CascadedShadows/SetupCascades.slang</c>). The maps of the first cascades follow
    /// the camera in each frame, as the shadows near the camera need.
    /// </summary>
    private const int FirstKeptSunView = FirstFarCascade;

    private const int KeptSunViewCount = CascadeCount - FirstKeptSunView;

    /// <summary>
    /// How many times wider than its view's fit a kept map is, so that it covers the fit while the camera moves. Its
    /// map has as many times more texels along an edge, so that its texels keep their size.
    /// The margin is Pesce's idea ("add a bit of space", the source of <c>KEPT_MAP_TURN</c>); its size is Magic's own.
    /// </summary>
    private const float KeptMapGrowth = 1.25f;

    /// <summary>
    /// The bytes of the fit of one kept map, the twin of <c>KeptFit</c> in <c>CascadedShadows/SetupCascades.slang</c>.
    /// </summary>
    private const int KeptFitBytes = 48;

    /// <summary>
    /// The bytes of the fit of one view of the sun in this frame, the twin of <c>SunViewFit</c> in
    /// <c>CascadedShadows/SetupCascades.slang</c>.
    /// </summary>
    private const int SunViewFitBytes = 32;

    /// <summary>
    /// The bytes of the clears of the kept maps: the arguments of the one draw that clears a map, then a count of 0 or
    /// 1 for each kept map.
    /// </summary>
    private const int KeptClearBytes = 16 + (KeptSunViewCount * sizeof(uint));

    /// <summary>
    /// The matrix, the frustum and the texel size of each cascade for the culling: all zero, as the GPU writes the
    /// cascades' own (<see cref="CasterViews.GpuViews"/>). Never written.
    /// </summary>
    private static readonly Matrix4x4[] _noMatrices = new Matrix4x4[CascadeCount];

    private static readonly GpuFrustum[] _noFrustums = new GpuFrustum[CascadeCount];

    private static readonly float[] _noTexelSizes = new float[CascadeCount];

    // The resources of each cascade, made once each, so that a frame formats no text.
    private static readonly ResourceHandle<GpuTexture>[] _maps = CreateIds<GpuTexture>("Cascade shadow map");

    private static readonly ResourceHandle<GpuBuffer>[] _viewRows = CreateIds<GpuBuffer>("Cascade view");

    private static readonly ResourceHandle<GpuBuffer>[] _drawConstants = CreateIds<GpuBuffer>("Cascade draw constants");

    private readonly CascadedShadowsSettings _settings;

    private readonly CasterDepth _casterDepth;

    private readonly ShaderEntry _setupCascades;

    private readonly ShaderEntry _partitionBounds;

    private readonly ShaderEntry _tightenCascades;

    private readonly ShaderEntry _keepSunMaps;

    /// <summary>
    /// The shaders that clear a kept map of the sun in a frame that draws it: a triangle over the whole map at the far
    /// depth, 0.
    /// </summary>
    private readonly DrawShaders _clearKeptMap;

    private readonly SunShadows _sunShadows;

    /// <summary>
    /// What each view holds of its cascades this frame, by its index.
    /// </summary>
    private readonly List<ViewCascades> _views = [];

    internal Renderer(CascadedShadowsSettings settings, Assets assets)
    {
        _settings = settings;
        _sunShadows = new SunShadows(assets);
        _casterDepth = new CasterDepth(assets);
        _setupCascades = ShaderEntry.Create(assets, "CascadedShadows/SetupCascades", "SetupCascades");
        _partitionBounds = ShaderEntry.Create(assets, "CascadedShadows/SetupCascades", "ComputePartitionBounds");
        _tightenCascades = ShaderEntry.Create(assets, "CascadedShadows/SetupCascades", "TightenCascades");
        _keepSunMaps = ShaderEntry.Create(assets, "CascadedShadows/SetupCascades", "KeepSunMaps");
        _clearKeptMap = DrawShaders.CreateFullscreen(assets, "CascadedShadows/SetupCascades", "ClearKeptMapPixel") with
        {
            Depth = DepthMode.Always,
        };
    }

    /// <summary>
    /// The views step: the cascades of the sun for the view, as the first views that cast shadows. With no sun, or
    /// before the passes that fit them are ready, there are none.
    /// </summary>
    public CasterViews? Render(in RenderFrame frame, RenderGraph graph, in CascadeInputs input)
    {
        while (_views.Count <= frame.View)
        {
            _views.Add(new ViewCascades());
        }

        ViewCascades cascades = _views[frame.View];
        cascades.Views.Clear();
        cascades.Fitted = default;
        cascades.FittedCount = 0;
        cascades.ShadingRows = default;
        cascades.MaskedViewCount = 0;

        // With nothing that casts a shadow, the sun needs no map.
        if (!CasterDepth.HasCasters(input.World))
            return default(CasterViews);

        if (input.World.Sun is { } sun)
            AddCascades(frame, graph, cascades, input.View, sun, input.Proxies.HasValue);

        int count = cascades.Views.Count;

        return new CasterViews(
            _noMatrices.AsMemory(0, count),
            _noFrustums.AsMemory(0, count),
            _noTexelSizes.AsMemory(0, count),
            cascades.Fitted,
            cascades.FittedCount,
            cascades.MaskedViewCount
        );
    }

    /// <summary>
    /// The draw step: each cascade's casters into its map, and the constants that the surfaces step reads.
    /// </summary>
    public DrawnCascades? Render(in RenderFrame frame, RenderGraph graph, in CascadeDrawInputs input)
    {
        ViewCascades cascades = _views[frame.View];
        int count = cascades.FittedCount;
        if (count == 0)
            return null;

        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);

        // The map of each cascade. A kept map whose pass waits for a shader is drawn again in the next frame, which
        // the render graph tells.
        _casterDepth.FindFailedShaders(frame, graph, input.World, input.Draws);
        CascadeConstants row = new()
        {
            Sampler = sampler,
            FittedViews = cascades.ShadingRows,
            FittedCount = (uint)count,
        };

        // The surfaces step reads the rows of the sun's views that the GPU wrote in this frame
        // (fetch_directional_shadow), so its pass waits for them, and each map.
        cascades.Reads.Clear();
        cascades.Reads.Add(cascades.ShadingRows);
        for (int i = 0; i < count; i++)
        {
            if (!TryDrawCascade(frame, graph, input, cascades, i, out GpuTexture map))
                return null;

            row.Cascades[i] = map;
            cascades.Reads.Add(map);
        }

        GpuBuffer constants = graph.GetConstants(frame, CascadedShadowsResources.CascadeConstants, row);
        if (frame.LacksResource)
            return null;

        graph.Link(constants, CollectionsMarshal.AsSpan(cascades.Reads));

        return new DrawnCascades(constants);
    }

    /// <summary>
    /// The surfaces step: the sun's shadow, when its maps are drawn, at each surface of the view, into the image that
    /// the shading reads.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in SunShadowInputs input) =>
        _sunShadows.Draw(frame, graph, input, _settings.ScreenSpace);

    /// <summary>
    /// The resource of each cascade, named as <paramref name="prefix"/> and the index of the cascade.
    /// </summary>
    private static ResourceHandle<T>[] CreateIds<T>(string prefix)
        where T : struct
    {
        ResourceHandle<T>[] ids = new ResourceHandle<T>[CascadeCount];
        for (int i = 0; i < ids.Length; i++)
        {
            ids[i] = new ResourceHandle<T>($"{prefix} {i}");
        }

        return ids;
    }

    /// <summary>
    /// The buffer of the view row of the <paramref name="index"/>th cascade of the step's view. The passes that fit a
    /// cascade write it, and the cascade's map draws with it.
    /// </summary>
    private static GpuBuffer GetViewRow(in RenderFrame frame, RenderGraph graph, int index) =>
        graph.GetBuffer(frame, new BufferDescription(_viewRows[index], Unsafe.SizeOf<GpuView>()));

    /// <summary>
    /// The cascades of the sun for the view, which the GPU makes in <see cref="CullStage.LightViewSetup"/>: the static
    /// split of Bevy's <c>calculate_cascade_bounds</c>, then each cascade fitted to the samples of this frame's whole
    /// prepass that it holds, as the tight partition bounds of Sample Distribution Shadow Maps. The culling,
    /// the maps and the surfaces step read what it writes in the same frame, so a sudden move of the camera finds
    /// every surface in a cascade. Before its passes are ready, the sun has no cascades and casts no shadow. The
    /// camera's view keeps the maps from <see cref="FirstKeptSunView"/> on across frames
    /// (<see cref="AddKeptSunMaps"/>). A capture view has its own cascades, fitted to its own depth, and keeps no map:
    /// the camera's cascades hold only the surfaces that the camera sees. It has as many cascades as the camera, as
    /// each view of Bevy has (<c>build_directional_light_cascades</c>, <c>crates/bevy_light/src/cascade.rs</c>, Bevy
    /// v0.20.1): with one cascade, a face of a probe that saw far out of a window had texels of more than a metre, and
    /// the biases of that size put a floor above its roof, into the sun.
    /// </summary>
    private void AddCascades(
        in RenderFrame frame,
        RenderGraph graph,
        ViewCascades cascades,
        in RenderView view,
        in Sun sun,
        bool hasProxies
    )
    {
        if (
            !graph.IsReady(frame, _setupCascades, _partitionBounds, _tightenCascades, _keepSunMaps)
            || !graph.IsReady(frame, _clearKeptMap.Vertex, _clearKeptMap.Pixel)
        )
            return;

        bool isCapture = view.CaptureOf is not null;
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
            MaximumDistance = _settings.MaximumDistance,
            CascadeCount = CascadeCount,
            Exposure = view.Exposure,
            FrameCount = view.FrameCount,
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
            row.TextureSizes[i] = GetSunMapSize(i, isCapture, false);
        }

        if (!isCapture)
            AddKeptSunMaps(frame, graph, cascades, hasProxies, ref row);

        GpuBuffer setup = graph.GetConstants(frame, CascadedShadowsResources.CascadeSetup, row);
        if (frame.LacksResource)
            return;

        int steppedWidth = (view.Size.Width + DepthPixelStep - 1) / DepthPixelStep;
        int steppedHeight = (view.Size.Height + DepthPixelStep - 1) / DepthPixelStep;
        graph
            .Compute("Fit cascades", _setupCascades, new GpuConstants(setup.Id), CullStage.LightViewSetup)
            .Reads(setup)
            .Writes(written)
            .Writes(partitions)
            .Dispatch(1);
        graph
            .Compute("Cascade partition bounds", _partitionBounds, new GpuConstants(setup.Id), CullStage.LightViewSetup)
            .Reads(setup, fitted, view.Row, view.Depth)
            .Writes(partitions)
            .DispatchOver(steppedWidth, steppedHeight);
        graph
            .Compute("Tighten cascades", _tightenCascades, new GpuConstants(setup.Id), CullStage.LightViewSetup)
            .Reads(setup, partitions)
            .Writes(written)
            .Dispatch(1);
        cascades.Fitted = fitted;
        cascades.FittedCount = CascadeCount;
        cascades.ShadingRows = fitted;

        // A capture view keeps no map, so the culling gives each of its cascades the receiver mask.
        cascades.MaskedViewCount = CascadeCount;
        if (!isCapture)
        {
            // A kept map outlasts the camera's place, so the culling gives it no receiver mask: a surface that comes
            // into view finds its casters in the map.
            cascades.MaskedViewCount = FirstKeptSunView;

            // The rows that the culling reads of a kept map, its view row and its clear, after the fit of this frame.
            written[1] = row.ShadingRows;
            graph
                .Compute("Keep sun maps", _keepSunMaps, new GpuConstants(setup.Id), CullStage.LightViewSetup)
                .Reads(setup, fits)
                .Writes(written)
                .Writes(row.KeptFits, row.Clears)
                .Dispatch(1);
            cascades.ShadingRows = row.ShadingRows;
            cascades.KeptClears = row.Clears;
        }

        // The GPU writes each cascade's matrices into its view row, the culling's rows and the surfaces step's rows,
        // so the view here holds only its map.
        for (int i = 0; i < CascadeCount; i++)
        {
            bool isKept = !isCapture && i >= FirstKeptSunView;
            cascades.Views.Add(new CascadeView(GetSunMapSize(i, isCapture, isKept), isKept));
        }
    }

    /// <summary>
    /// The buffers and the maps of the camera's kept maps of the sun, into <paramref name="row"/>. A map that lacks
    /// what it was drawn with, such as a new one, draws again in this frame, and so does each map when the fits that
    /// they were drawn with are lost. <paramref name="hasProxies"/> tells whether the culling of this frame has the
    /// proxies of the meshes, which the maps draw with.
    /// </summary>
    private void AddKeptSunMaps(
        in RenderFrame frame,
        RenderGraph graph,
        ViewCascades cascades,
        bool hasProxies,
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
            new BufferDescription(CascadedShadowsResources.SunShadowViews, CascadeCount * Unsafe.SizeOf<GpuCullView>())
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
        cascades.KeptMapsHaveProxies = hasProxies;
        for (int slot = 0; slot < KeptSunViewCount; slot++)
        {
            int index = FirstKeptSunView + slot;
            TextureDescription map = CasterDepth.CreateTarget(_maps[index], GetSunMapSize(index, false, true));
            if (keptFits.IsStale || graph.GetKept(frame, map, hasProxies).IsStale)
                row.StaleKeptMaps |= 1u << slot;
        }
    }

    /// <summary>
    /// The texels along an edge of the map of the <paramref name="index"/>th cascade. A kept map is
    /// <see cref="KeptMapGrowth"/> times larger. The first cascade of a capture view has the setting's texels, without
    /// the first cascade's growth: that growth is for the floor near the camera, and the picture of a capture view is
    /// small.
    /// </summary>
    private int GetSunMapSize(int index, bool isCapture, bool isKept) =>
        isCapture ? GetCascadeSize(Math.Max(index, 1))
        : isKept ? (int)(GetCascadeSize(index) * KeptMapGrowth)
        : GetCascadeSize(index);

    /// <summary>
    /// The texels along an edge of the map of the <paramref name="index"/>th cascade.
    /// </summary>
    private int GetCascadeSize(int index) =>
        index switch
        {
            0 => _settings.DirectionalMapSize * FirstCascadeMapGrowth,
            < FirstFarCascade => _settings.DirectionalMapSize,
            _ => FarCascadeShadowMapSize,
        };

    /// <summary>
    /// Draws the casters that the culling kept for the <paramref name="index"/>th cascade into its map, with
    /// <see cref="CasterDepth"/> and the view row that the GPU wrote (<see cref="AddCascades"/>). A kept map carries
    /// from frame to frame, and is cleared only in a frame that draws it.
    /// </summary>
    /// <returns>False when the step stops, because an ask of the step failed.</returns>
    private bool TryDrawCascade(
        in RenderFrame frame,
        RenderGraph graph,
        in CascadeDrawInputs input,
        ViewCascades cascades,
        int index,
        out GpuTexture map
    )
    {
        CascadeView cascade = cascades.Views[index];
        GpuWorld world = input.World;
        DrawLists draws = input.Draws;
        TextureDescription description = CasterDepth.CreateTarget(_maps[index], cascade.Size);
        map = cascade.IsKept
            ? graph.GetKept(frame, description, cascades.KeptMapsHaveProxies).Resource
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
        if (cascade.IsKept)
        {
            int slot = index - FirstKeptSunView;
            graph
                .Draw(
                    "Shadow map clear",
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
            cascade.IsKept
        );

        return true;
    }

    /// <summary>
    /// One cascade: the texels along an edge of its map, and whether it is a kept map. Its matrices are on the GPU.
    /// </summary>
    private readonly record struct CascadeView(int Size, bool IsKept);

    /// <summary>
    /// What a view holds of its cascades this frame, kept across frames so that a frame allocates nothing.
    /// </summary>
    private sealed class ViewCascades
    {
        /// <summary>
        /// The rows of the sun's views that the culling reads: the rows that the GPU fits in this frame, then the rows
        /// of the kept maps; none before its pass is ready.
        /// </summary>
        public GpuBuffer Fitted;

        /// <summary>
        /// The rows of the sun's views that the surfaces step reads: <see cref="Fitted"/>, or in the camera's view the
        /// rows that the kept maps were drawn with.
        /// </summary>
        public GpuBuffer ShadingRows;

        /// <summary>
        /// How many of the first cascades keep only the casters whose shadow can fall on what the camera sees.
        /// </summary>
        public int MaskedViewCount;

        /// <summary>
        /// The arguments and the counts of the draws that clear the kept maps of the sun.
        /// </summary>
        public GpuBuffer KeptClears;

        /// <summary>
        /// Whether the kept maps of the sun draw with the proxies in this frame, which they are made from.
        /// </summary>
        public bool KeptMapsHaveProxies;

        /// <summary>
        /// How many cascades <see cref="Fitted"/> holds: <see cref="CascadeCount"/>, or 0 before its passes are
        /// ready.
        /// </summary>
        public int FittedCount;

        /// <summary>
        /// The cascades that are drawn in this frame, in the order of <see cref="CasterViews"/>.
        /// </summary>
        public List<CascadeView> Views { get; } = [];

        public List<Resource> Reads { get; } = [];
    }
}

/// <summary>
/// What the views step takes: the view, the world, whose sun casts the shadow, and the proxies of the meshes, which
/// the culling of this frame gives the kept maps of the sun.
/// </summary>
public readonly record struct CascadeInputs(RenderView View, GpuWorld World, MeshProxies? Proxies);

/// <summary>
/// What the draw step takes: the world, and the draws that the culling kept for each view that casts shadows.
/// </summary>
public readonly record struct CascadeDrawInputs(GpuWorld World, DrawLists Draws);

/// <summary>
/// What the surfaces step takes: the G-buffer of the view, which the renderer drew, the world, and the maps of the
/// cascades, or none when the draw step drew none.
/// </summary>
public readonly record struct SunShadowInputs(GBuffer GBuffer, GpuWorld World, DrawnCascades? Maps);
