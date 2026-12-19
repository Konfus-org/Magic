using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.GpuCulling;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Resources;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.ShadowMaps;

/// <summary>
/// The shadow maps of each view: the views of the lights that cast shadows, and their maps, drawn with what the
/// culling kept for each.
/// </summary>
/// <remarks>
/// <para>
/// It has three render steps for each view. The views step makes the <see cref="CasterViews"/>: the cascades of the
/// sun for the view, then the six cube faces of each point light, each
/// spot light, then the six cube faces of each rect light, in the order of the world's lights. The culling keeps what
/// each of them sees. The draw step draws each view's list into its map, and makes the
/// <see cref="DrawnShadowMaps"/>. The surfaces step writes the shadows of the maps at each surface
/// into the renderer's <see cref="SurfaceImages.DirectionalVisibility"/> and
/// <see cref="SurfaceImages.LocalLightVisibility"/>, which a renderer's shading reads.
/// </para>
/// <para>
/// Each shadow view has a depth texture of its own, not a tile of an atlas: the GPU provider sets the viewport to the
/// whole target, and an indirect draw sets no scissor, so a tile would need its own clip in the vertex stage and a
/// clamp in each sample. The heap makes the id of a texture as cheap to pass as a tile's place. Render thread.
/// </para>
/// </remarks>
public sealed class Renderer
    : IRender<ShadowInputs, CasterViews>,
        IRender<ShadowDrawInputs, DrawnShadowMaps>,
        IRenderFrom<SurfaceShadowInputs>
{
    /// <summary>
    /// The cascades of the sun's shadow, as many as Bevy's <c>MAX_CASCADES_PER_LIGHT</c>, which
    /// <c>ShadowMaps/Shadows.slang</c> holds. More cascades keep more texels near the camera.
    /// </summary>
    internal const int CascadeCount = 4;

    /// <summary>
    /// The debug view of the sun's cascades, which the surfaces step draws over the base colour that the shading draws
    /// for it.
    /// </summary>
    internal static readonly DebugView CascadesView = new SurfaceDebugView(
        "ShadowMaps",
        "Cascades",
        "The sun's cascade that shadows each surface, a hue for each, as Bevy's cascade view.",
        SurfaceDebugView.Albedo,
        OutputMode.Display
    );

    /// <summary>
    /// The debug view of <see cref="SurfaceImages.DirectionalVisibility"/>, which the shading draws.
    /// </summary>
    internal static readonly DebugView SunVisibilityView = new SurfaceDebugView(
        "ShadowMaps",
        "SunVisibility",
        "The part of the sun's or the moon's light that its shadow map leaves at each surface, from 0 to 1.",
        SurfaceDebugView.DirectionalVisibility,
        OutputMode.RawValue
    );

    /// <summary>
    /// A size of a map's texel in metres that is under the error of each level of detail but a mesh itself.
    /// </summary>
    private const float FinestTexel = 1e-6f;

    /// <summary>
    /// The pass that fits each cascade to its samples reads each pixel of the depth at this step, in each direction:
    /// the twin of <c>PARTITION_PIXEL_STEP</c> in SetupCascades.slang.
    /// </summary>
    private const int DepthPixelStep = 2;

    /// <summary>
    /// The proportion of overlap each cascade has with the previous cascade: Bevy's default, the twin of
    /// <c>CASCADES_OVERLAP_PROPORTION</c> in <c>ShadowMaps/Shadows.slang</c>.
    /// </summary>
    private const float OverlapProportion = 0.2f;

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
    /// <see cref="ShadowMapsSettings.DirectionalShadowMapSize"/>. The first cascade holds the surfaces nearest the
    /// camera, where a texel of the map covers the most pixels: with the setting's texels, the edge of a sun patch on
    /// a floor near the camera showed the texels as a comb of steps.
    /// </summary>
    private const int FirstCascadeMapGrowth = 2;

    /// <summary>
    /// The first cascade, from 0, whose map the camera's view keeps across frames: the far cascades. A kept map draws
    /// again in its turn, each fourth frame, and at once when it does not cover
    /// its view's fit of this frame or the sun turned (<c>KeepSunMaps</c> in <c>ShadowMaps/SetupCascades.slang</c>).
    /// The maps of the first cascades follow the camera in each frame, as the shadows near the camera need.
    /// </summary>
    private const int FirstKeptSunView = FirstFarCascade;

    private const int KeptSunViewCount = CascadeCount - FirstKeptSunView;

    /// <summary>
    /// How many times wider than its view's fit a kept map is, so that it covers the fit while the camera moves. Its
    /// map has as many times more texels along an edge, so that its texels keep their size.
    /// </summary>
    private const float KeptMapGrowth = 1.25f;

    /// <summary>
    /// The bytes of the fit of one kept map, the twin of <c>KeptFit</c> in <c>ShadowMaps/SetupCascades.slang</c>.
    /// </summary>
    private const int KeptFitBytes = 48;

    /// <summary>
    /// The bytes of the fit of one view of the sun in this frame, the twin of <c>SunViewFit</c> in
    /// <c>ShadowMaps/SetupCascades.slang</c>.
    /// </summary>
    private const int SunViewFitBytes = 32;

    /// <summary>
    /// The bytes of the clears of the kept maps: the arguments of the one draw that clears a map, then a count of 0 or
    /// 1 for each kept map.
    /// </summary>
    private const int KeptClearBytes = 16 + (KeptSunViewCount * sizeof(uint));

    private readonly ShadowMapsSettings _settings;

    private readonly DepthShaders _depthShaders;

    private readonly ShaderEntry _setupCascades;

    private readonly ShaderEntry _partitionBounds;

    private readonly ShaderEntry _tightenCascades;

    private readonly ShaderEntry _keepSunMaps;

    /// <summary>
    /// The shaders that clear a kept map of the sun in a frame that draws it: a triangle over the whole map at the far
    /// depth, 0.
    /// </summary>
    private readonly DrawShaders _clearKeptMap;

    private readonly SurfaceShadows _surfaceShadows;

    private readonly List<IndirectRange> _proxyRanges = [];

    /// <summary>
    /// Whether the depth shader of each batch of the world failed, by the index of the batch, as the draw step found
    /// it in this frame, and whether the depth shaders of the proxies failed.
    /// </summary>
    private readonly List<bool> _isFailed = [];

    private bool _isProxyFailed;

    /// <summary>
    /// What each view holds of its shadows this frame, by its index.
    /// </summary>
    private readonly List<ViewShadows> _views = [];

    // The names of the resources, made once each, so that a frame formats no text.
    private readonly List<string> _cascadeNames = [];

    private readonly List<string> _pointNames = [];

    private readonly List<string> _spotNames = [];

    private readonly List<string> _viewRowNames = [];

    private readonly List<string> _drawConstantNames = [];

    internal Renderer(ShadowMapsSettings settings, Assets assets)
    {
        _settings = settings;
        _surfaceShadows = new SurfaceShadows(assets);
        _depthShaders = new DepthShaders(
            assets,
            ShaderEntry.Create(assets, "Shading/Mesh", "DrawMeshVertex", ShaderStage.Vertex)
        );
        _setupCascades = ShaderEntry.Create(assets, "ShadowMaps/SetupCascades", "SetupCascades");
        _partitionBounds = ShaderEntry.Create(assets, "ShadowMaps/SetupCascades", "ComputePartitionBounds");
        _tightenCascades = ShaderEntry.Create(assets, "ShadowMaps/SetupCascades", "TightenCascades");
        _keepSunMaps = ShaderEntry.Create(assets, "ShadowMaps/SetupCascades", "KeepSunMaps");
        _clearKeptMap = DrawShaders.CreateFullscreen(assets, "ShadowMaps/SetupCascades", "ClearKeptMapPixel") with
        {
            Depth = DepthMode.Always,
        };
    }

    /// <summary>
    /// The views step: the views of the lights that cast shadows, as Bevy's <c>prepare_lights</c> makes them.
    /// </summary>
    public CasterViews? Render(in RenderFrame frame, RenderGraph graph, in ShadowInputs input)
    {
        while (_views.Count <= frame.View)
        {
            _views.Add(new ViewShadows());
        }

        ViewShadows shadows = _views[frame.View];
        shadows.Views.Clear();
        shadows.FirstFaces.Clear();
        shadows.Faces.Clear();
        shadows.Fitted = default;
        shadows.FittedCount = 0;
        shadows.ShadingRows = default;
        shadows.MaskedViewCount = 0;

        // With nothing that casts a shadow, no light needs a map.
        if (!HasCasters(input.World.Batches.Span))
            return default(CasterViews);

        if (input.World.Sun is { } sun)
            AddCascades(frame, graph, shadows, input.View, sun);

        // A capture view shares the camera's maps of the lights, which do not follow the view (the draw step).
        if (input.View.CaptureOf is not null)
            return CreateCasterViews(shadows);

        // Bevy's point_light_shadow_maps_count and spot_light_shadow_maps_count: the first lights of each kind that
        // cast shadows have a map. A point light has the six cube faces, in Bevy's order, and a spot light one view at
        // the size of the sun's cascades, as Bevy's. Magic: a rect light casts its shadow from its centre, so it is a
        // point light here, and counts as one.
        int points = 0;
        int spots = 0;
        foreach (ref readonly GpuLight light in input.Lights.List.Span)
        {
            bool isSpot = light.IsSpot;
            int index = isSpot ? spots : points;
            int max = isSpot ? _settings.MaxSpotLightShadowMaps : _settings.MaxPointLightShadowMaps;
            if (!light.CastsShadows || index >= max)
            {
                shadows.FirstFaces.Add(-1);
                continue;
            }

            shadows.FirstFaces.Add(shadows.Faces.Count);
            int slot = isSpot ? _settings.MaxPointLightShadowMaps + index : index;
            int size = isSpot ? _settings.DirectionalShadowMapSize : _settings.PointShadowMapSize;
            Vector3 position = light.Position;
            float range = light.Range;
            int faces = isSpot ? 1 : LightViews.CubeFaceCount;

            // The maps of a light are drawn in this frame when one of them does not hold the light as it is now.
            LightKey key = GetKey(shadows, slot, light, size, input.World);
            bool isDrawn = false;
            for (int face = 0; face < faces; face++)
            {
                string name = isSpot
                    ? GetName(_spotNames, "Spot shadow map", index)
                    : GetName(_pointNames, "Point shadow map", (index * faces) + face);
                isDrawn |= graph.GetKept(frame, CreateMap(name, size), key).IsStale;
            }

            for (int face = 0; face < faces; face++)
            {
                (Matrix4x4 viewFromWorld, Matrix4x4 clipFromView) = isSpot
                    ? LightViews.CreateSpotView(light)
                    : LightViews.CreateCubeFaceView(position, face);
                ShadowView view = new(
                    viewFromWorld,
                    clipFromView,
                    GpuFrustum.FromClipFromWorld(viewFromWorld * clipFromView).WithFar(viewFromWorld, range),
                    size,
                    false,
                    false,
                    isSpot
                        ? GetName(_spotNames, "Spot shadow map", index)
                        : GetName(_pointNames, "Point shadow map", (index * faces) + face)
                );

                // The culling gets the view only when its kept map is drawn in this frame.
                shadows.Faces.Add(new LightFace(view, isDrawn ? shadows.Views.Count : -1, key));
                if (isDrawn)
                    shadows.Views.Add(view);
            }

            if (isSpot)
                spots++;
            else
                points++;
        }

        return CreateCasterViews(shadows);
    }

    /// <summary>
    /// The draw step: each shadow view's casters into its map, and the constants that the surfaces step reads.
    /// </summary>
    public DrawnShadowMaps? Render(in RenderFrame frame, RenderGraph graph, in ShadowDrawInputs input)
    {
        ViewShadows shadows = _views[frame.View];
        ReadOnlySpan<GpuLight> lights = input.Lights.List.Span;
        // The maps of the lights: a capture view's are those of its camera's view, which drew them before it. When
        // the camera's view did not draw them all in this frame, the capture view's lights are unshadowed.
        bool isCapture = input.View.CaptureOf is not null;
        ViewShadows? lightMaps =
            input.View.CaptureOf is not { } owner ? shadows
            : _views[owner].DrawnFrame == frame.Index ? _views[owner]
            : null;

        // With no map of a light, every light is unshadowed. A kept map has no view in a frame that does not draw it,
        // so the views of the frame do not tell whether there is a map.
        int sunViewCount = shadows.FittedCount;
        int mapCount = sunViewCount + (lightMaps?.Faces.Count ?? 0);
        if (mapCount == 0)
            return null;

        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);
        GpuBuffer lightRows = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing("Shadow lights", (long)lights.Length * Unsafe.SizeOf<GpuShadowLight>())
        );

        // The maps of the sun's views, the first views, then the map of each face of the lights. A kept map whose
        // pass waits for a shader is drawn again in the next frame, which the render graph tells.
        FindFailedShaders(frame, graph, input);
        shadows.Maps.Clear();
        for (int i = 0; i < mapCount; i++)
        {
            if (isCapture && i >= sunViewCount && lightMaps is { } camera)
            {
                shadows.Maps.Add(camera.Maps[camera.FittedCount + i - sunViewCount]);

                continue;
            }

            LightFace face =
                i < sunViewCount ? new LightFace(shadows.Views[i], i, default) : shadows.Faces[i - sunViewCount];
            if (!TryDrawShadowView(frame, graph, input, shadows, face, out GpuTexture map))
                return null;

            shadows.Maps.Add(map);
        }

        shadows.DrawnFrame = frame.Index;

        // A map that was drawn without the proxies, or with them, is drawn again when that changes.
        shadows.HadProxies = input.Proxies.HasValue;

        // The row of each clustered light: its cube faces or its spot map, or none.
        Span<GpuShadowLight> rows = graph.Upload<GpuShadowLight>(lightRows, lights.Length);
        ShadowConstants row = new()
        {
            Sampler = sampler,
            Lights = lightRows,
            FittedViews = shadows.ShadingRows,
            FittedCount = (uint)sunViewCount,
        };
        for (int i = 0; i < sunViewCount; i++)
        {
            row.Cascades[i] = shadows.Maps[i];
        }

        GpuBuffer constants = graph.GetConstants(frame, "Shadow constants", row);
        if (frame.LacksResource)
            return null;

        for (int i = 0; i < lights.Length; i++)
        {
            rows[i] = default;
            int first = lightMaps is not null && i < lightMaps.FirstFaces.Count ? lightMaps.FirstFaces[i] : -1;
            if (first < 0)
                continue;

            int faces = lights[i].IsSpot ? 1 : LightViews.CubeFaceCount;
            for (int face = 0; face < faces; face++)
            {
                rows[i].Faces[face] = shadows.Maps[sunViewCount + first + face];
            }
        }

        shadows.Reads.Clear();
        shadows.Reads.Add(lightRows);

        // The surfaces step reads the rows of the sun's views that the GPU wrote in this frame
        // (fetch_directional_shadow), so its pass waits for them.
        if (!shadows.ShadingRows.IsNone)
            shadows.Reads.Add(shadows.ShadingRows);

        foreach (GpuTexture map in shadows.Maps)
        {
            shadows.Reads.Add(map);
        }

        graph.Link(constants, CollectionsMarshal.AsSpan(shadows.Reads));

        return new DrawnShadowMaps(constants);
    }

    /// <summary>
    /// The surfaces step: the shadows of the maps, when they are drawn, at each surface of the view, into the images
    /// that the shading reads.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in SurfaceShadowInputs input) =>
        _surfaceShadows.Draw(frame, graph, input, _settings.ScreenSpaceShadows);

    /// <summary>
    /// The <see cref="CasterViews"/> of the views that <paramref name="shadows"/> draws in this frame.
    /// </summary>
    private static CasterViews CreateCasterViews(ViewShadows shadows)
    {
        if (shadows.ClipFromWorld.Length < shadows.Views.Count)
        {
            int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)shadows.Views.Count);
            shadows.ClipFromWorld = new Matrix4x4[capacity];
            shadows.Frustums = new GpuFrustum[capacity];
            shadows.TexelSizes = new float[capacity];
        }

        for (int i = 0; i < shadows.Views.Count; i++)
        {
            shadows.ClipFromWorld[i] = shadows.Views[i].ClipFromWorld;
            shadows.Frustums[i] = shadows.Views[i].Frustum;
            shadows.TexelSizes[i] = shadows.Views[i].TexelSize;
        }

        return new CasterViews(
            shadows.ClipFromWorld.AsMemory(0, shadows.Views.Count),
            shadows.Frustums.AsMemory(0, shadows.Views.Count),
            shadows.TexelSizes.AsMemory(0, shadows.Views.Count),
            shadows.Fitted,
            shadows.FittedCount,
            shadows.MaskedViewCount
        );
    }

    private static bool HasCasters(ReadOnlySpan<DrawBatch> batches)
    {
        foreach (DrawBatch batch in batches)
        {
            if (batch.CastsShadows)
                return true;
        }

        return false;
    }

    /// <summary>
    /// The name at <paramref name="index"/> in <paramref name="names"/>, made the first time it is asked for.
    /// </summary>
    private static string GetName(List<string> names, string prefix, int index)
    {
        while (names.Count <= index)
        {
            names.Add($"{prefix} {names.Count}");
        }

        return names[index];
    }

    private static TextureDescription CreateMap(string name, int size) =>
        new(name, size, size, GpuFormat.D32Sfloat, TextureUsages.DepthTarget | TextureUsages.Sampled);

    /// <summary>
    /// What the map of the light in <paramref name="slot"/> is made from in this frame: the light, the map's size,
    /// the instances, the count of the frames in which an instance moved within the light's range, and whether the
    /// proxies are drawn.
    /// </summary>
    private static LightKey GetKey(ViewShadows shadows, int slot, in GpuLight light, int size, in GpuWorld world)
    {
        while (shadows.Kept.Count <= slot)
        {
            shadows.Kept.Add(default);
        }

        ref KeptLight kept = ref CollectionsMarshal.AsSpan(shadows.Kept)[slot];
        Vector3 position = light.Position;
        float range = light.Range;
        if (kept.MovedVersion != world.MovedVersion)
        {
            // The world tells only where the last move was. A move in a frame that this step missed can be anywhere.
            bool isMoveMissed = world.MovedVersion - kept.MovedVersion > 1;
            kept.MovedVersion = world.MovedVersion;
            Vector3 nearest = Vector3.Clamp(position, world.MovedMin, world.MovedMax);
            if (isMoveMissed || Vector3.DistanceSquared(nearest, position) <= range * range)
                kept.Moves++;
        }

        return new LightKey(
            position,
            light.Direction,
            range,
            light.OuterAngle,
            size,
            world.InstanceCount,
            world.InstancesVersion,
            kept.Moves,
            shadows.HadProxies
        );
    }

    private static bool IsFailed(RenderGraph graph, in DrawShaders shaders) =>
        graph.GetState(shaders.Vertex, shaders.Pixel) == GpuState.Failed;

    /// <summary>
    /// The buffer of the view row of the <paramref name="index"/>th shadow view of the step's view. The passes that
    /// fit a cascade write it, and the shadow view's map draws with it.
    /// </summary>
    private GpuBuffer GetViewRow(in RenderFrame frame, RenderGraph graph, int index) =>
        graph.GetBuffer(
            frame,
            new BufferDescription(GetName(_viewRowNames, "Shadow view", index), Unsafe.SizeOf<GpuView>())
        );

    /// <summary>
    /// Finds each batch whose depth shader failed, and tells <paramref name="frame"/> that it casts no shadow.
    /// </summary>
    /// <remarks>
    /// A shader that failed does not build again. The draw step records no pass for it, so that no kept map waits for
    /// a pass that the frame leaves out each time.
    /// </remarks>
    private void FindFailedShaders(in RenderFrame frame, RenderGraph graph, in ShadowDrawInputs input)
    {
        _isFailed.Clear();
        foreach (DrawBatch batch in input.World.Batches.Span)
        {
            bool isFailed = batch.CastsShadows && IsFailed(graph, GetShaders(batch, false));
            _isFailed.Add(isFailed);
            if (isFailed)
            {
                frame.Fail(
                    RenderFailure.Shader,
                    "A material casts no shadow",
                    "the depth shader of a material was not built."
                );
            }
        }

        _isProxyFailed =
            input.Proxies is { } proxies && graph.GetState(proxies.Vertex, proxies.DepthPixel) == GpuState.Failed;
    }

    /// <summary>
    /// The cascades of the sun for the view, which the GPU makes in <see cref="CullStage.LightViewSetup"/>: the static
    /// split of Bevy's <c>calculate_cascade_bounds</c>, then each cascade fitted to the samples of this frame's whole
    /// prepass that it holds, as the tight partition bounds of Sample Distribution Shadow Maps. The culling,
    /// the maps and the surfaces step read what it writes in the same frame, so a sudden move of the camera finds
    /// every surface in a cascade. Before its passes are ready, the sun has no cascades and casts no shadow. The
    /// camera's view keeps the maps from <see cref="FirstKeptSunView"/> on across frames
    /// (<see cref="AddKeptSunMaps"/>). A capture view has one cascade, fitted to its own depth, and keeps no map: the
    /// camera's cascades hold only the surfaces that the camera sees.
    /// </summary>
    private void AddCascades(
        in RenderFrame frame,
        RenderGraph graph,
        ViewShadows shadows,
        in RenderView view,
        in Sun sun
    )
    {
        if (
            !graph.IsReady(frame, _setupCascades, _partitionBounds, _tightenCascades, _keepSunMaps)
            || !graph.IsReady(frame, _clearKeptMap.Vertex, _clearKeptMap.Pixel)
        )
            return;

        bool isCapture = view.CaptureOf is not null;
        int cascadeCount = isCapture ? 1 : CascadeCount;
        GpuBuffer fitted = graph.GetBuffer(
            frame,
            new BufferDescription("Fitted cascades", CascadeCount * Unsafe.SizeOf<GpuCullView>())
        );
        GpuBuffer fits = graph.GetBuffer(frame, new BufferDescription("Sun view fits", CascadeCount * SunViewFitBytes));
        GpuBuffer partitions = graph.GetBuffer(
            frame,
            new BufferDescription("Cascade partition bounds", CascadeCount * 6 * sizeof(uint))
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
            CascadeCount = (uint)cascadeCount,
            OverlapProportion = OverlapProportion,
            Exposure = view.Exposure,
            FrameCount = view.FrameCount,
            View = view.Row,
            Depth = view.Depth,
            Partitions = partitions,
            ShadowDepthBias = GpuDirectionalLight.DefaultShadowDepthBias,
            ShadowNormalBias = GpuDirectionalLight.DefaultShadowNormalBias,
            KeptMapGrowth = KeptMapGrowth,
        };
        Span<GpuResource> written = stackalloc GpuResource[cascadeCount + 2];
        written[0] = fitted;
        written[1] = fits;
        for (int i = 0; i < cascadeCount; i++)
        {
            // The same buffer as the one that the view's map draws with (TryDrawShadowView).
            GpuBuffer viewRow = GetViewRow(frame, graph, i);
            written[i + 2] = viewRow;
            row.ViewRows[i] = viewRow;
            row.TextureSizes[i] = GetSunMapSize(i, isCapture, false);
        }

        // Each partition's box starts empty: its min at the largest order-keeping uint and its max at the least.
        Span<uint> empty = stackalloc uint[CascadeCount * 6];
        for (int i = 0; i < empty.Length; i++)
        {
            empty[i] = i % 6 < 3 ? uint.MaxValue : 0u;
        }

        if (!isCapture)
            AddKeptSunMaps(frame, graph, shadows, ref row);

        graph.Upload(partitions, empty);
        GpuBuffer setup = graph.GetConstants(frame, "Cascade setup", row);
        if (frame.LacksResource)
            return;

        int steppedWidth = (view.Size.Width + DepthPixelStep - 1) / DepthPixelStep;
        int steppedHeight = (view.Size.Height + DepthPixelStep - 1) / DepthPixelStep;
        graph
            .Compute("Fit cascades", _setupCascades, new GpuConstants(setup.Id), CullStage.LightViewSetup)
            .Reads(setup)
            .Writes(written)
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
        shadows.Fitted = fitted;
        shadows.FittedCount = cascadeCount;
        shadows.ShadingRows = fitted;

        // A capture view keeps no map, so the culling gives each of its cascades the receiver mask.
        shadows.MaskedViewCount = cascadeCount;
        if (!isCapture)
        {
            // A kept map outlasts the camera's place, so the culling gives it no receiver mask: a surface that comes
            // into view finds its casters in the map.
            shadows.MaskedViewCount = FirstKeptSunView;

            // The rows that the culling reads of a kept map, its view row and its clear, after the fit of this frame.
            written[1] = row.ShadingRows;
            graph
                .Compute("Keep sun maps", _keepSunMaps, new GpuConstants(setup.Id), CullStage.LightViewSetup)
                .Reads(setup, fits)
                .Writes(written)
                .Writes(row.KeptFits, row.Clears)
                .Dispatch(1);
            shadows.ShadingRows = row.ShadingRows;
            shadows.KeptClears = row.Clears;
        }

        // The GPU writes each view's matrices into its view row, the culling's rows and the surfaces step's rows, so
        // the view here holds only its map.
        for (int i = 0; i < cascadeCount; i++)
        {
            bool isKept = !isCapture && i >= FirstKeptSunView;
            int size = GetSunMapSize(i, isCapture, isKept);
            shadows.Views.Add(new ShadowView(default, default, default, size, true, isKept, GetSunMapName(i)));
        }
    }

    /// <summary>
    /// The buffers and the maps of the camera's kept maps of the sun, into <paramref name="row"/>. A map that lacks
    /// what it was drawn with, such as a new one, draws again in this frame, and so does each map when the fits that
    /// they were drawn with are lost.
    /// </summary>
    private void AddKeptSunMaps(
        in RenderFrame frame,
        RenderGraph graph,
        ViewShadows shadows,
        ref SetupCascadesConstants row
    )
    {
        Kept<GpuBuffer> keptFits = graph.GetKept(
            frame,
            new BufferDescription("Kept sun fits", KeptSunViewCount * KeptFitBytes)
        );
        row.KeptFits = keptFits.Resource;
        row.ShadingRows = graph.GetBuffer(
            frame,
            new BufferDescription("Sun shadow views", CascadeCount * Unsafe.SizeOf<GpuCullView>())
        );
        row.Clears = graph.GetBuffer(
            frame,
            new BufferDescription("Kept sun map clears", KeptClearBytes, BufferUsages.Storage | BufferUsages.Indirect)
        );
        row.FirstKeptView = FirstKeptSunView;

        // A map drawn with the proxies, or without them, draws again when that changes.
        shadows.KeptMapsHadProxies = shadows.HadProxies;
        for (int slot = 0; slot < KeptSunViewCount; slot++)
        {
            int index = FirstKeptSunView + slot;
            TextureDescription map = CreateMap(GetSunMapName(index), GetSunMapSize(index, false, true));
            if (keptFits.IsStale || graph.GetKept(frame, map, shadows.KeptMapsHadProxies).IsStale)
                row.StaleKeptMaps |= 1u << slot;
        }
    }

    /// <summary>
    /// The name of the map of the <paramref name="index"/>th cascade.
    /// </summary>
    private string GetSunMapName(int index) => GetName(_cascadeNames, "Cascade shadow map", index);

    /// <summary>
    /// The texels along an edge of the map of the <paramref name="index"/>th cascade. A kept map is
    /// <see cref="KeptMapGrowth"/> times larger. The one cascade of a capture view has the setting's texels, without
    /// the first cascade's growth: that growth is for the floor near the camera, and the picture of a capture view is
    /// small.
    /// </summary>
    private int GetSunMapSize(int index, bool isCapture, bool isKept) =>
        isCapture ? _settings.DirectionalShadowMapSize
        : isKept ? (int)(GetCascadeSize(index) * KeptMapGrowth)
        : GetCascadeSize(index);

    /// <summary>
    /// The texels along an edge of the map of the <paramref name="index"/>th cascade.
    /// </summary>
    private int GetCascadeSize(int index) =>
        index switch
        {
            0 => _settings.DirectionalShadowMapSize * FirstCascadeMapGrowth,
            < FirstFarCascade => _settings.DirectionalShadowMapSize,
            _ => FarCascadeShadowMapSize,
        };

    /// <summary>
    /// Draws the casters that the culling kept for the shadow view of <paramref name="face"/> into its map: each
    /// batch that casts shadows with its material's depth, the first clearing the map, then the proxies of the
    /// casters, as their atlases cut them out, in one pass over the proxy draws of the batches that cast shadows. A
    /// kept map carries from frame to frame, and with a draw index of -1 it is not drawn. A map of the sun is drawn
    /// each frame, with the view row that the GPU wrote (<see cref="AddCascades"/>).
    /// </summary>
    /// <returns>False when the step stops, because an ask of the step failed.</returns>
    private bool TryDrawShadowView(
        in RenderFrame frame,
        RenderGraph graph,
        in ShadowDrawInputs input,
        ViewShadows shadows,
        in LightFace face,
        out GpuTexture map
    )
    {
        ShadowView shadowView = face.View;
        int index = face.DrawIndex;
        RenderView view = input.View;
        GpuWorld world = input.World;
        DrawLists draws = input.Draws;
        TextureDescription description = CreateMap(shadowView.Name, shadowView.Size);
        map =
            shadowView.IsKept ? graph.GetKept(frame, description, shadows.KeptMapsHadProxies).Resource
            : shadowView.IsSunView ? graph.GetTexture(frame, description)
            : graph.GetKept(frame, description, face.Key).Resource;
        if (index < 0)
            return !frame.LacksResource;

        // The draws read the shadow view as their view, and the world; the material's depth needs nothing else.
        GpuBuffer viewRow = GetViewRow(frame, graph, index);
        DrawConstants constants = new()
        {
            View = viewRow.Id,
            World = world.Constants.Id,
            InstanceSlots = draws.Slots.Id,
        };
        if (!shadowView.IsSunView)
        {
            graph.Upload(
                viewRow,
                [
                    GpuView.CreateStill(
                        shadowView.ViewFromWorld,
                        shadowView.ClipFromView,
                        shadowView.ClipFromWorld,
                        shadowView.Size,
                        view.Exposure,
                        view.FrameCount
                    ),
                ]
            );
        }

        GpuBuffer drawConstants = graph.GetConstants(
            frame,
            GetName(_drawConstantNames, "Shadow draw constants", index),
            constants
        );
        if (frame.LacksResource)
            return false;

        ReadOnlySpan<GpuResource> reads = [drawConstants, viewRow, draws.Slots];
        GpuConstants header = new(drawConstants.Id);
        ReadOnlySpan<DrawBatch> batches = world.Batches.Span;
        bool isCleared = false;

        // A kept map of the sun is cleared only in a frame that draws it, which the GPU tells with the count of the
        // clear (KeepSunMaps). In the other frames the culling skips its view, so it keeps its depth.
        if (shadowView.IsKept)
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
                    header,
                    CullStage.LightViews
                )
                .DrawIndirectCount(
                    shadows.KeptClears,
                    shadows.KeptClears,
                    [new IndirectRange(0, 16 + ((ulong)slot * sizeof(uint)), 1)]
                );
            isCleared = true;
        }

        for (int i = 0; i < batches.Length; i++)
        {
            DrawBatch batch = batches[i];
            if (!batch.CastsShadows || _isFailed[i])
                continue;

            TargetLoad load = isCleared ? TargetLoad.Keep : TargetLoad.Clear;
            isCleared = true;
            graph
                .Draw(
                    batch.Phase == BatchPhase.Masked ? "Shadow map masked" : "Shadow map",
                    GetShaders(batch, shadowView.IsSunView),
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget { Texture = map, Load = load },
                    },
                    header,
                    CullStage.LightViews
                )
                .Reads(reads)
                .Reads(world.Constants)
                .DrawBatch(draws, DrawLists.FirstCasterList + index, i, batch);
        }

        _proxyRanges.Clear();
        for (int i = 0; i < batches.Length; i++)
        {
            if (batches[i].CastsShadows && batches[i].Phase is BatchPhase.Opaque or BatchPhase.Masked)
                _proxyRanges.Add(draws.GetProxyRange(DrawLists.FirstCasterList + index, i));
        }

        if (input.Proxies is { } proxies && !_isProxyFailed && _proxyRanges.Count > 0)
        {
            DrawShaders shaders = new(proxies.Vertex, proxies.DepthPixel)
            {
                Depth = DepthMode.TestAndWrite,
                Cull = CullMode.None,
                DepthClamp = shadowView.IsSunView,
            };
            graph
                .Draw(
                    "Shadow map proxies",
                    shaders,
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget { Texture = map, Load = isCleared ? TargetLoad.Keep : TargetLoad.Clear },
                    },
                    new GpuConstants(drawConstants.Id, proxies.Table.Id),
                    CullStage.LightViews
                )
                .Reads(reads)
                .Reads(world.Constants)
                .Reads(proxies.Table)
                .DrawIndirectCount(draws.ProxyArguments, draws.ProxyCounts, CollectionsMarshal.AsSpan(_proxyRanges));
            isCleared = true;
        }

        // A map with no caster is cleared with no draw, so that it shows no shadow and a kept map is not stale.
        if (!isCleared)
        {
            graph
                .Draw(
                    "Shadow map empty",
                    GetShaders(default, shadowView.IsSunView),
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget { Texture = map, Load = TargetLoad.Clear },
                    },
                    header,
                    CullStage.LightViews
                )
                .DrawTriangle(Rectangle.Empty);
        }

        return true;
    }

    /// <summary>
    /// The shaders of a batch's shadow draws: Bevy's shadow pipeline, which culls as the material's prepass does. Only
    /// a masked batch evaluates its material, to cut out its shadow; the others share one pixel stage that does
    /// nothing. The views of the sun clamp their depth, as Bevy's <c>UNCLIPPED_DEPTH_ORTHO</c> where the GPU has it,
    /// so that what is nearer to the light than a view's near plane still casts. Bevy's emulation clamps each
    /// vertex, and the depth inside a large triangle then runs behind it: a roof's ridge in front of the near plane
    /// fell behind the logs under its eave, and the sun lit them through it.
    /// </summary>
    private DrawShaders GetShaders(in DrawBatch batch, bool isDepthClamped) =>
        _depthShaders.Get(batch, batch.IsDoubleSided ? CullMode.None : CullMode.Back, isDepthClamped);

    /// <summary>
    /// One view of a light: its matrices, the texels along an edge of its map, whether it is a cascade of the sun,
    /// whose depth is clamped, whether it is a kept map of the sun, and the map's name. The matrices and the frustum of
    /// a view of the sun are zero, as the GPU writes them.
    /// </summary>
    private readonly record struct ShadowView(
        Matrix4x4 ViewFromWorld,
        Matrix4x4 ClipFromView,
        GpuFrustum Frustum,
        int Size,
        bool IsSunView,
        bool IsKept,
        string Name
    )
    {
        public Matrix4x4 ClipFromWorld => ViewFromWorld * ClipFromView;

        /// <summary>
        /// The metres across a texel of the map, for the levels of detail of its casters: none for a view of the sun.
        /// </summary>
        public float TexelSize => IsSunView ? 0 : FinestTexel;
    }

    /// <summary>
    /// A face of a point or rect light or the view of a spot light, its index in the views that the culling gets,
    /// which is -1 when its kept map is not drawn in this frame, and what its kept map is made from.
    /// </summary>
    private readonly record struct LightFace(ShadowView View, int DrawIndex, LightKey Key);

    /// <summary>
    /// What a kept map of a light is made from: a change to any of it draws the map again.
    /// </summary>
    private readonly record struct LightKey(
        Vector3 Position,
        Vector3 Direction,
        float Range,
        float OuterAngle,
        int Size,
        int InstanceCount,
        uint InstancesVersion,
        uint Moves,
        bool HasProxies
    );

    /// <summary>
    /// What the step counts for the kept map of one light.
    /// </summary>
    private struct KeptLight
    {
        /// <summary>
        /// The world's count of the frames in which an instance moved, as of the last frame.
        /// </summary>
        public uint MovedVersion;

        /// <summary>
        /// Counts the frames in which an instance moved within the light's range.
        /// </summary>
        public uint Moves;
    }

    /// <summary>
    /// What a view holds of its shadows this frame, kept across frames so that a frame allocates nothing.
    /// </summary>
    private sealed class ViewShadows
    {
        public Matrix4x4[] ClipFromWorld = [];

        public GpuFrustum[] Frustums = [];

        public float[] TexelSizes = [];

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
        /// How many of the first views of the sun keep only the casters whose shadow can fall on what the camera sees.
        /// </summary>
        public int MaskedViewCount;

        /// <summary>
        /// The arguments and the counts of the draws that clear the kept maps of the sun.
        /// </summary>
        public GpuBuffer KeptClears;

        /// <summary>
        /// Whether the kept maps of the sun are drawn with the proxies, which they are made from.
        /// </summary>
        public bool KeptMapsHadProxies;

        /// <summary>
        /// Whether the last draw step had proxies to draw.
        /// </summary>
        public bool HadProxies;

        /// <summary>
        /// The frame in which the draw step drew all of <see cref="Maps"/>, which a capture view shares; none before.
        /// </summary>
        public uint DrawnFrame = uint.MaxValue;

        /// <summary>
        /// How many cascades <see cref="Fitted"/> holds: <see cref="Renderer.CascadeCount"/>, 1 in a capture view, or
        /// 0 before its passes are ready.
        /// </summary>
        public int FittedCount;

        /// <summary>
        /// The views that are drawn in this frame, in the order of <see cref="CasterViews"/>.
        /// </summary>
        public List<ShadowView> Views { get; } = [];

        /// <summary>
        /// The index in <see cref="Faces"/> of the first face of each light of the world, by its index; -1 for a light
        /// with no map.
        /// </summary>
        public List<int> FirstFaces { get; } = [];

        /// <summary>
        /// Each face of the lights that have a map.
        /// </summary>
        public List<LightFace> Faces { get; } = [];

        /// <summary>
        /// The kept map of each light: the point and rect lights by their order, then the spot lights.
        /// </summary>
        public List<KeptLight> Kept { get; } = [];

        /// <summary>
        /// The map of each view of the sun, then of each of <see cref="Faces"/>.
        /// </summary>
        public List<GpuTexture> Maps { get; } = [];

        public List<GpuResource> Reads { get; } = [];
    }
}

/// <summary>
/// What the views step takes: the view, the world, and its lights, which cast the shadows.
/// </summary>
public readonly record struct ShadowInputs(RenderView View, GpuWorld World, WorldLights Lights);

/// <summary>
/// What the draw step takes: the view, the world, its lights, their views, and the draws that the culling kept for
/// each.
/// </summary>
public readonly record struct ShadowDrawInputs(
    RenderView View,
    GpuWorld World,
    WorldLights Lights,
    CasterViews Views,
    DrawLists Draws,
    MeshProxies? Proxies
);

/// <summary>
/// What the surfaces step takes: the G-buffer of the view, which the renderer drew, the world, its lights, and the
/// maps, or none when the draw step drew none.
/// </summary>
public readonly record struct SurfaceShadowInputs(
    GBuffer GBuffer,
    GpuWorld World,
    WorldLights Lights,
    DrawnShadowMaps? Maps
);
