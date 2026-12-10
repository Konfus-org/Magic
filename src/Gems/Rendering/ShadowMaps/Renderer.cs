using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics;
using Magic.Media;
using Magic.Utils;

namespace Magic.ShadowMaps;

/// <summary>
/// The shadow maps of each view: the views of the lights that cast shadows, and their maps, drawn with what the
/// culling kept for each.
/// </summary>
/// <remarks>
/// <para>
/// It has three render steps for each view. The views step makes the <see cref="CasterViews"/>: the cascades of the
/// sun for the view, then the six cube faces of each point light, then each spot light, in the order of the scene's
/// lights. The culling keeps what each of them sees. The draw step draws each view's list into its map, and makes the
/// <see cref="DrawnShadowMaps"/>. The surfaces step writes the shadows of the maps and the contact shadows at each
/// surface into Core's <see cref="SurfaceImages.DirectionalVisibility"/> and
/// <see cref="SurfaceImages.LocalLightVisibility"/>, which its shading reads.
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
    /// The cascades of the sun's shadow, as many as Bevy's <c>MAX_CASCADES_PER_LIGHT</c>, which the shading's
    /// <c>Lights.slang</c> holds. More cascades keep more texels near the camera.
    /// </summary>
    internal const int CascadeCount = 4;

    /// <summary>
    /// The debug view of the sun's cascades, which the surfaces step draws over the base colour that the shading draws
    /// for it.
    /// </summary>
    internal static readonly DebugView CascadesView = new(
        "ShadowMaps",
        "Cascades",
        "The sun's cascade that shadows each surface, a hue for each, as Bevy's cascade view."
    )
    {
        Surface = new SurfaceDebugView(SurfaceDebugView.Albedo, SurfaceDebugKind.Surface),
    };

    /// <summary>
    /// The debug view of <see cref="SurfaceImages.DirectionalVisibility"/>, which the shading draws.
    /// </summary>
    internal static readonly DebugView SunVisibilityView = new(
        "ShadowMaps",
        "SunVisibility",
        "The part of the sun's or the moon's light that its shadow map and its contact shadows leave at each surface, from 0 to 1."
    )
    {
        Surface = new SurfaceDebugView(SurfaceDebugView.DirectionalVisibility, SurfaceDebugKind.SurfaceValue),
    };

    /// <summary>
    /// A size of a map's texel in metres that is under the error of each level of detail but a mesh itself.
    /// </summary>
    private const float FinestTexel = 1e-6f;

    /// <summary>
    /// The passes that fit the cascades read each pixel of the depth at this step, in each direction: the twin of
    /// <c>PIXEL_STEP</c> in DepthBounds.slang and of <c>PARTITION_PIXEL_STEP</c> in SetupCascades.slang.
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
    /// The least radius of a caster's bounding sphere, as a part of the radius of a cascade, at which it casts in that
    /// cascade, as Unreal Engine's <c>r.Shadow.RadiusThreshold</c>. Smaller casters cast in the near cascades and not
    /// in the far ones, so a small prop stops casting at a distance while a tree and the terrain cast to the horizon.
    /// </summary>
    private const float CasterRadiusThreshold = 0.01f;

    /// <summary>
    /// Metres from the camera to the near bound of the first cascade. Nearer surfaces are not shadowed.
    /// </summary>
    private const float MinimumDistance = 0.1f;

    /// <summary>
    /// Metres towards the sun, from the receivers of a cascade, within which a caster keeps its own depth in the map, as
    /// Godot's <c>directional_shadow_pancake_size</c>. A caster farther towards the sun clamps to the near plane, and its
    /// penumbra is as narrow as that of a caster at this distance.
    /// </summary>
    private const float SunCasterReach = 20;

    /// <summary>
    /// Metres from the camera to the far bound of the first cascade. The bounds of the cascades between it and the
    /// maximum distance grow by the same factor each.
    /// </summary>
    private const float FirstCascadeFarBound = 10;

    private readonly ShadowMapsSettings _settings;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _vertex;

    private readonly ShaderEntry _depthPixel;

    private readonly ShaderEntry _maskedDepthPixel;

    private readonly ShaderEntry _depthBounds;

    private readonly ShaderEntry _setupCascades;

    private readonly ShaderEntry _partitionBounds;

    private readonly ShaderEntry _tightenCascades;

    private readonly SurfaceShadows _surfaceShadows;

    private readonly Dictionary<(ShaderTypeArgument, bool, bool), DrawShaders> _shaders = [];

    private readonly List<IndirectRange> _proxyRanges = [];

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

    internal Renderer(ShadowMapsSettings settings, Assets assets, IGraphicsApi gpu)
    {
        _settings = settings;
        _gpu = gpu;
        _surfaceShadows = new SurfaceShadows(assets, gpu);
        _vertex = PassShaders.GetEntry(assets, "Shading/Mesh", "DrawMeshVertex", ShaderStage.Vertex);
        _depthPixel = PassShaders.GetEntry(assets, "Shading/Depth", "DrawDepthPixel", ShaderStage.Pixel);
        _maskedDepthPixel = PassShaders.GetEntry(assets, "Shading/Depth", "DrawMaskedDepthPixel", ShaderStage.Pixel);
        _depthBounds = PassShaders.GetEntry(assets, "ShadowMaps/DepthBounds", "cs_depth_bounds");
        _setupCascades = PassShaders.GetEntry(assets, "ShadowMaps/SetupCascades", "cs_setup_cascades");
        _partitionBounds = PassShaders.GetEntry(assets, "ShadowMaps/SetupCascades", "cs_partition_bounds");
        _tightenCascades = PassShaders.GetEntry(assets, "ShadowMaps/SetupCascades", "cs_tighten_cascades");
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
        shadows.LightViews.Clear();
        shadows.Faces.Clear();
        if (input.Scene.IsWorldNew)
            shadows.Generation++;
        shadows.Fitted = default;
        if (input.Scene.Sun is { } sun)
            AddCascades(frame, graph, shadows, input.View, sun);

        // Bevy's point_light_shadow_maps_count and spot_light_shadow_maps_count: the first lights of each kind that
        // cast shadows have a map. A point light has the six cube faces, in Bevy's order, and a spot light one view at
        // the size of the sun's cascades, as Bevy's.
        int points = 0;
        int spots = 0;
        foreach (SceneLight light in input.Scene.LightList.Span)
        {
            int index = light.IsSpot ? spots : points;
            int max = light.IsSpot ? _settings.MaxSpotLightShadowMaps : _settings.MaxPointLightShadowMaps;
            if (!light.CastsShadows || index >= max)
            {
                shadows.LightViews.Add(-1);
                continue;
            }

            shadows.LightViews.Add(shadows.Faces.Count);
            int slot = light.IsSpot ? _settings.MaxPointLightShadowMaps + index : index;
            int size = light.IsSpot ? _settings.DirectionalShadowMapSize : _settings.PointShadowMapSize;
            bool isDrawn = IsDrawn(shadows, slot, light, size, input);
            int faces = light.IsSpot ? 1 : LightViews.CubeFaceCount;
            for (int face = 0; face < faces; face++)
            {
                (Matrix4x4 viewFromWorld, Matrix4x4 clipFromView) = light.IsSpot
                    ? LightViews.CreateSpotView(light)
                    : LightViews.CreateCubeFaceView(light.Position, face);
                ShadowView view = new(
                    viewFromWorld,
                    clipFromView,
                    FrustumPlanes.FromClipFromWorld(viewFromWorld * clipFromView).WithFar(viewFromWorld, light.Range),
                    size,
                    false,
                    light.IsSpot
                        ? GetName(_spotNames, "Spot shadow map", index)
                        : GetName(_pointNames, "Point shadow map", (index * faces) + face)
                );

                // The culling gets the view only when its kept map is drawn in this frame.
                shadows.Faces.Add(new LightFace(view, isDrawn ? shadows.Views.Count : -1));
                if (isDrawn)
                    shadows.Views.Add(view);
            }

            if (light.IsSpot)
                spots++;
            else
                points++;
        }

        if (shadows.ClipFromWorld.Length < shadows.Views.Count)
        {
            int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)shadows.Views.Count);
            shadows.ClipFromWorld = new Matrix4x4[capacity];
            shadows.Frustums = new FrustumPlanes[capacity];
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
            shadows.FittedCount
        );
    }

    /// <summary>
    /// The draw step: each shadow view's casters into its map, and the constants that the shading reads.
    /// </summary>
    public DrawnShadowMaps? Render(in RenderFrame frame, RenderGraph graph, in ShadowDrawInputs input)
    {
        ViewShadows shadows = _views[frame.View];
        ReadOnlySpan<SceneLight> lights = input.Scene.LightList.Span;

        // With no view of a light, or nothing that casts a shadow, there is no map to draw, and every light is
        // unshadowed.
        if (input.Views.ClipFromWorld.IsEmpty || !HasCasters(input.Scene.Batches.Span))
            return null;

        RenderView view = input.View;
        Result<GpuSampler> sampler = _gpu.GetSampler(Samplers.TrilinearClamp);
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription("Shadow constants", Marshal.SizeOf<ShadowConstants>()),
            view.Index
        );
        Result<GpuBuffer> lightRows = _gpu.GetBuffer(
            new BufferDescription(
                "Shadow lights",
                (long)
                    BitOperations.RoundUpToPowerOf2(
                        (ulong)Math.Max(lights.Length, 1) * (ulong)Marshal.SizeOf<GpuShadowLight>()
                    )
            ),
            view.Index
        );
        Result found = Result.FindFailure(sampler, constants, lightRows);
        if (!found.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The shadow maps were not made", found.Error);

            return null;
        }

        // The maps of the sun's cascades, the first views, then the map of each face of the lights.
        shadows.Maps.Clear();
        int cascadeCount = shadows.FittedCount;
        int mapCount = cascadeCount + shadows.Faces.Count;
        for (int i = 0; i < mapCount; i++)
        {
            LightFace face = i < cascadeCount ? new LightFace(shadows.Views[i], i) : shadows.Faces[i - cascadeCount];
            Result<GpuTexture> map = DrawShadowView(graph, input, face.View, face.DrawIndex);
            if (!map.Ok)
            {
                frame.Fail(RenderFailure.Pass, "A shadow map is not drawn", map.Error);

                return null;
            }

            shadows.Maps.Add(map.Value);
        }

        // The kept maps now hold what the views step asked for, when each of their passes ran: a pass whose shaders
        // are not built yet is left out, so its map is drawn again in the next frame. A map that was drawn without
        // the proxies, or with them, is drawn again when that changes.
        bool isWhole = AreShadersReady(input);
        foreach (ref KeptLight kept in CollectionsMarshal.AsSpan(shadows.Kept))
        {
            if (kept.IsAsked && isWhole)
            {
                kept.Key = kept.Asked;
                kept.Frame = view.FrameCount;
            }

            kept.IsAsked = false;
        }

        if (shadows.HadProxies != input.Proxies.HasValue)
        {
            shadows.HadProxies = input.Proxies.HasValue;
            shadows.Generation++;
        }

        // The row of each clustered light: its cube faces or its spot map, or none.
        Span<GpuShadowLight> rows = graph.Upload<GpuShadowLight>(lightRows.Value, lights.Length);
        ShadowConstants row = new()
        {
            Sampler = sampler.Value,
            Lights = lightRows.Value,
            FittedViews = shadows.Fitted,
            FittedCount = (uint)shadows.FittedCount,
        };
        for (int i = 0; i < cascadeCount; i++)
        {
            row.Cascades[i] = shadows.Maps[i];
        }

        if ((rows.IsEmpty && !lights.IsEmpty) || !graph.Upload(constants.Value, [row]))
        {
            frame.FailUpload("The shadow maps were not made");

            return null;
        }

        for (int i = 0; i < lights.Length; i++)
        {
            rows[i] = default;
            int first = shadows.LightViews[i];
            if (first < 0)
                continue;

            int faces = lights[i].IsSpot ? 1 : LightViews.CubeFaceCount;
            for (int face = 0; face < faces; face++)
            {
                rows[i].Faces[face] = shadows.Maps[cascadeCount + first + face];
            }
        }

        shadows.Reads.Clear();
        shadows.Reads.Add(constants.Value);
        shadows.Reads.Add(lightRows.Value);

        // The shading reads the cascades that the GPU fitted in this frame (get_cascade), so the passes wait for them.
        if (shadows.Fitted != GpuBuffer.None)
            shadows.Reads.Add(shadows.Fitted);

        foreach (GpuTexture map in shadows.Maps)
        {
            shadows.Reads.Add(map);
        }

        return new DrawnShadowMaps(constants.Value, ToMemory(shadows.Reads, ref shadows.ReadArray));
    }

    /// <summary>
    /// The surfaces step: the shadows of the maps, when they are drawn, and the contact shadows at each surface of the
    /// view, into the images that the shading reads.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in SurfaceShadowInputs input)
    {
        Result drawn = _surfaceShadows.Draw(graph, input, frame.DebugView == CascadesView);
        if (!drawn.Ok)
            frame.Fail(RenderFailure.Pass, "The shadows of the surfaces are not drawn", drawn.Error);
    }

    private static bool HasCasters(ReadOnlySpan<SceneBatch> batches)
    {
        foreach (SceneBatch batch in batches)
        {
            if (batch.CastsShadows)
                return true;
        }

        return false;
    }

    /// <summary>
    /// The items of <paramref name="list"/> in <paramref name="array"/>, which grows to hold them, so a frame allocates
    /// nothing.
    /// </summary>
    private static ReadOnlyMemory<T> ToMemory<T>(List<T> list, ref T[] array)
    {
        if (array.Length < list.Count)
            array = new T[(int)BitOperations.RoundUpToPowerOf2((uint)list.Count)];

        list.CopyTo(array);

        return array.AsMemory(0, list.Count);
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

    /// <summary>
    /// Whether the map of the light in <paramref name="slot"/> is drawn in this frame: when the light, the map's
    /// size or the instances changed, an instance moved within the light's range, or the map was not asked for in the
    /// frame before.
    /// </summary>
    private static bool IsDrawn(ViewShadows shadows, int slot, in SceneLight light, int size, in ShadowInputs input)
    {
        while (shadows.Kept.Count <= slot)
        {
            shadows.Kept.Add(default);
        }

        ref KeptLight kept = ref CollectionsMarshal.AsSpan(shadows.Kept)[slot];
        GpuScene scene = input.Scene;
        if (kept.MovedVersion != scene.MovedVersion)
        {
            kept.MovedVersion = scene.MovedVersion;
            Vector3 nearest = Vector3.Clamp(light.Position, scene.MovedMin, scene.MovedMax);
            if (Vector3.DistanceSquared(nearest, light.Position) <= light.Range * light.Range)
                kept.Moves++;
        }

        kept.Asked = new LightKey(
            light.Position,
            light.Direction,
            light.Range,
            light.OuterAngle,
            size,
            scene.InstanceCount,
            scene.InstancesVersion,
            kept.Moves,
            shadows.Generation
        );
        kept.IsAsked = true;

        return kept.Asked != kept.Key || kept.Frame + 1 != input.View.FrameCount;
    }

    /// <summary>
    /// Whether the shaders of each pass that draws a light's map are built, so that no pass of a map is left out.
    /// </summary>
    private bool AreShadersReady(in ShadowDrawInputs input)
    {
        foreach (SceneBatch batch in input.Scene.Batches.Span)
        {
            if (!batch.CastsShadows)
                continue;

            DrawShaders shaders = GetShaders(batch, false);
            if (_gpu.GetState(shaders.Vertex, shaders.Pixel) != GpuState.Ready)
                return false;
        }

        return input.Proxies is not { } proxies || _gpu.GetState(proxies.Vertex, proxies.DepthPixel) == GpuState.Ready;
    }

    /// <summary>
    /// The cascades of the sun for the view, which the GPU makes in <see cref="RenderStage.LightViewSetup"/>, fitted to
    /// the depth of this frame's whole prepass, as MJP's Shadows sample fits them in <c>Shadows/SetupShadows.hlsl</c>:
    /// the depth reduction of Sample Distribution Shadow Maps, then each cascade and its view row from it. The culling,
    /// the maps and the shading of the cascades read what it writes in the same frame, so a sudden move of the camera
    /// finds every surface in a cascade. Before its passes are ready, the sun has no cascades and casts no shadow.
    /// </summary>
    private void AddCascades(
        in RenderFrame frame,
        RenderGraph graph,
        ViewShadows shadows,
        in RenderView view,
        in SceneSun sun
    )
    {
        if (
            _gpu.GetState(_depthBounds) != GpuState.Ready
            || _gpu.GetState(_setupCascades) != GpuState.Ready
            || _gpu.GetState(_partitionBounds) != GpuState.Ready
            || _gpu.GetState(_tightenCascades) != GpuState.Ready
        )
            return;

        Result<GpuBuffer> bounds = _gpu.GetBuffer(
            new BufferDescription("Shadow depth bounds", 2 * sizeof(uint)),
            view.Index
        );
        Result<GpuBuffer> fitted = _gpu.GetBuffer(
            new BufferDescription("Fitted cascades", CascadeCount * Marshal.SizeOf<GpuCullView>()),
            view.Index
        );
        Result<GpuBuffer> setup = _gpu.GetBuffer(
            new BufferDescription("Cascade setup", Marshal.SizeOf<CascadeSetup>()),
            view.Index
        );
        Result<GpuBuffer> partitions = _gpu.GetBuffer(
            new BufferDescription("Cascade partition bounds", CascadeCount * 6 * sizeof(uint)),
            view.Index
        );
        Result found = Result.FindFailure(bounds, fitted, setup, partitions);
        if (!found.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The sun's cascades were not fitted", found.Error);

            return;
        }

        CascadeSetup row = new()
        {
            Bounds = bounds.Value,
            Fitted = fitted.Value,
            WorldFromView = view.Matrices.WorldFromView,
            DirectionToLight = sun.DirectionToLight,
            TanHalfFov = MathF.Tan(view.Matrices.VerticalFieldOfView / 2),
            AspectRatio = view.Size.Width / (float)view.Size.Height,
            MinimumDistance = MinimumDistance,
            MaximumDistance = _settings.MaximumDistance,
            FirstCascadeFarBound = FirstCascadeFarBound,
            CascadeCount = CascadeCount,
            CasterRadiusThreshold = CasterRadiusThreshold,
            OverlapProportion = OverlapProportion,
            Exposure = view.Exposure,
            FrameCount = view.FrameCount,
            View = view.Row,
            Depth = view.Depth,
            Partitions = partitions.Value,
            ShadowDepthBias = sun.ShadowDepthBias,
            ShadowNormalBias = sun.ShadowNormalBias,
            CasterReach = SunCasterReach,
        };
        Span<GpuResource> written = stackalloc GpuResource[CascadeCount + 1];
        written[0] = fitted.Value;
        for (int i = 0; i < CascadeCount; i++)
        {
            // The same buffer as the one that the cascade's map draws with (DrawShadowView).
            Result<GpuBuffer> viewRow = _gpu.GetBuffer(
                new BufferDescription(GetName(_viewRowNames, "Shadow view", i), Marshal.SizeOf<GpuView>()),
                view.Index
            );
            if (!viewRow.Ok)
            {
                frame.Fail(RenderFailure.Resource, "The sun's cascades were not fitted", viewRow.Error);

                return;
            }

            row.ViewRows[i] = viewRow.Value;
            row.TextureSizes[i] = GetCascadeSize(i);
            written[i + 1] = viewRow.Value;
        }

        // Each partition's box starts empty: its min at the largest order-keeping uint and its max at the least.
        Span<uint> empty = stackalloc uint[CascadeCount * 6];
        for (int i = 0; i < empty.Length; i++)
        {
            empty[i] = i % 6 < 3 ? uint.MaxValue : 0u;
        }

        if (
            !graph.Upload(bounds.Value, [uint.MaxValue, 0u])
            || !graph.Upload(setup.Value, [row])
            || !graph.Upload(partitions.Value, empty)
        )
        {
            frame.FailUpload("The sun's cascades were not fitted");

            return;
        }

        int steppedWidth = (view.Size.Width + DepthPixelStep - 1) / DepthPixelStep;
        int steppedHeight = (view.Size.Height + DepthPixelStep - 1) / DepthPixelStep;
        graph
            .Compute(
                "Shadow depth bounds",
                _depthBounds,
                new GpuConstants(view.Depth.Id, bounds.Value.Id, BitConverter.SingleToUInt32Bits(view.Matrices.Near)),
                RenderStage.LightViewSetup
            )
            .Reads(view.Depth)
            .Writes(bounds.Value)
            .DispatchOver(steppedWidth, steppedHeight);
        graph
            .Compute("Fit cascades", _setupCascades, new GpuConstants(setup.Value.Id), RenderStage.LightViewSetup)
            .Reads(setup.Value, bounds.Value)
            .Writes(written)
            .Dispatch(1);
        graph
            .Compute(
                "Cascade partition bounds",
                _partitionBounds,
                new GpuConstants(setup.Value.Id),
                RenderStage.LightViewSetup
            )
            .Reads(setup.Value, fitted.Value, view.Row, view.Depth)
            .Writes(partitions.Value)
            .DispatchOver(steppedWidth, steppedHeight);
        graph
            .Compute("Tighten cascades", _tightenCascades, new GpuConstants(setup.Value.Id), RenderStage.LightViewSetup)
            .Reads(setup.Value, partitions.Value)
            .Writes(written)
            .Dispatch(1);
        shadows.Fitted = fitted.Value;

        // The GPU writes each cascade's matrices into its view row, the culling's rows and the shading's rows, so the
        // view here holds only its map.
        for (int i = 0; i < CascadeCount; i++)
        {
            shadows.Views.Add(
                new ShadowView(
                    default,
                    default,
                    default,
                    GetCascadeSize(i),
                    true,
                    GetName(_cascadeNames, "Cascade shadow map", i)
                )
            );
        }
    }

    /// <summary>
    /// The texels along an edge of the map of the <paramref name="index"/>th cascade.
    /// </summary>
    private int GetCascadeSize(int index) =>
        index >= FirstFarCascade ? FarCascadeShadowMapSize : _settings.DirectionalShadowMapSize;

    /// <summary>
    /// Draws the casters that the culling kept for the <paramref name="index"/>th shadow view into its map: each batch
    /// that casts shadows with its material's depth, the first clearing the map, then the proxies of the casters, as
    /// their atlases cut them out, in one pass over the proxy draws of the batches that cast shadows. A kept map carries
    /// from frame to frame, and with an <paramref name="index"/> of -1 it is not drawn. A cascade's map is drawn each
    /// frame, with the view row that the GPU wrote (<see cref="AddCascades"/>).
    /// </summary>
    private Result<GpuTexture> DrawShadowView(
        RenderGraph graph,
        in ShadowDrawInputs input,
        in ShadowView shadowView,
        int index
    )
    {
        RenderView view = input.View;
        GpuScene scene = input.Scene;
        DrawLists draws = input.Draws;
        TextureDescription description = new(
            shadowView.Name,
            shadowView.Size,
            shadowView.Size,
            GpuFormat.D32Sfloat,
            TextureUsages.DepthTarget | TextureUsages.Sampled
        );
        Result<GpuTexture> map = shadowView.IsCascade
            ? _gpu.GetTransientTexture(description, view.Index)
            : _gpu.GetTexture(description, view.Index);
        if (index < 0)
            return map;

        Result<GpuBuffer> viewRow = _gpu.GetBuffer(
            new BufferDescription(GetName(_viewRowNames, "Shadow view", index), Marshal.SizeOf<GpuView>()),
            view.Index
        );
        Result<GpuBuffer> drawConstants = _gpu.GetBuffer(
            new BufferDescription(
                GetName(_drawConstantNames, "Shadow draw constants", index),
                Marshal.SizeOf<DrawConstants>()
            ),
            view.Index
        );
        Result found = Result.FindFailure(map, viewRow, drawConstants);
        if (!found.Ok)
            return Result.Failure(found.Error);

        // The draws read the shadow view as their view, and the scene; the material's depth needs nothing else.
        DrawConstants constants = new()
        {
            View = viewRow.Value.Id,
            Scene = scene.Constants.Id,
            FrameCount = view.FrameCount,
            InstanceSlots = draws.Slots.Id,
        };
        if (
            !shadowView.IsCascade
            && !graph.Upload(
                viewRow.Value,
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
            )
        )
            return Result.Failure("the upload ring has no room for a shadow view.");

        if (!graph.Upload(drawConstants.Value, [constants]))
            return Result.Failure("the upload ring has no room for a shadow view.");

        ReadOnlySpan<GpuResource> reads =
        [
            drawConstants.Value,
            viewRow.Value,
            scene.Constants,
            scene.Vertices,
            scene.Instances,
            scene.Meshes,
            scene.Materials,
            draws.Slots,
        ];
        GpuConstants header = new(drawConstants.Value.Id);
        ReadOnlySpan<SceneBatch> batches = scene.Batches.Span;
        bool isCleared = false;
        for (int i = 0; i < batches.Length; i++)
        {
            SceneBatch batch = batches[i];
            if (!batch.CastsShadows)
                continue;

            TargetLoad load = isCleared ? TargetLoad.Keep : TargetLoad.Clear;
            isCleared = true;
            graph
                .Draw(
                    batch.Phase == BatchPhase.Masked ? "Shadow map masked" : "Shadow map",
                    GetShaders(batch, shadowView.IsCascade),
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget { Texture = map.Value, Load = load },
                    },
                    header,
                    RenderStage.LightViews
                )
                .Reads(reads)
                .DrawIndexedIndirectCount(
                    draws.Indices,
                    draws.Arguments,
                    draws.Counts,
                    [draws.GetRange(DrawLists.FirstCasterList + index, i, batch)]
                );
        }

        if (input.Proxies is not { } proxies)
            return map;

        _proxyRanges.Clear();
        for (int i = 0; i < batches.Length; i++)
        {
            if (batches[i].CastsShadows && batches[i].Phase is BatchPhase.Opaque or BatchPhase.Masked)
                _proxyRanges.Add(draws.GetProxyRange(DrawLists.FirstCasterList + index, i));
        }

        if (_proxyRanges.Count == 0)
            return map;

        DrawShaders shaders = new(proxies.Vertex, proxies.DepthPixel)
        {
            Depth = DepthMode.TestAndWrite,
            Cull = CullMode.None,
            DepthClamp = shadowView.IsCascade,
        };
        graph
            .Draw(
                "Shadow map proxies",
                shaders,
                new GpuRenderTargets
                {
                    Depth = new GpuTarget
                    {
                        Texture = map.Value,
                        Load = isCleared ? TargetLoad.Keep : TargetLoad.Clear,
                    },
                },
                new GpuConstants(drawConstants.Value.Id, proxies.Table.Id),
                RenderStage.LightViews
            )
            .Reads(reads)
            .Reads(proxies.Table)
            .Reads(proxies.Reads.Span)
            .DrawIndirectCount(draws.ProxyArguments, draws.ProxyCounts, CollectionsMarshal.AsSpan(_proxyRanges));

        return map;
    }

    /// <summary>
    /// The shaders of a batch's shadow draws: Bevy's shadow pipeline, which culls as the material's prepass does. Only a
    /// masked batch evaluates its material, to cut out its shadow; the others share one pixel stage that does nothing.
    /// The cascades of the sun clamp their depth, as Bevy's <c>UNCLIPPED_DEPTH_ORTHO</c> where the GPU has it, so that
    /// what is nearer to the light than a cascade's near plane still casts. Bevy's emulation clamps each vertex, and the
    /// depth inside a large triangle then runs behind it: a roof's ridge in front of the near plane fell behind the logs
    /// under its eave, and the sun lit them through it.
    /// </summary>
    private DrawShaders GetShaders(in SceneBatch batch, bool isCascade)
    {
        bool isMasked = batch.Phase == BatchPhase.Masked;
        (ShaderTypeArgument, bool, bool) key = (isMasked ? batch.Material : default, batch.IsDoubleSided, isCascade);
        if (_shaders.TryGetValue(key, out DrawShaders shaders))
            return shaders;

        ShaderEntry pixel = isMasked ? _maskedDepthPixel with { TypeArguments = [batch.Material] } : _depthPixel;
        shaders = new DrawShaders(_vertex, pixel)
        {
            Depth = DepthMode.TestAndWrite,
            Cull = batch.IsDoubleSided ? CullMode.None : CullMode.Back,
            DepthClamp = isCascade,
        };
        _shaders[key] = shaders;

        return shaders;
    }

    /// <summary>
    /// One view of a light: its matrices, the texels along an edge of its map, whether it is a cascade of the sun, and
    /// the map's name. A cascade's matrices and frustum are zero, as the GPU writes them, and its depth is clamped.
    /// </summary>
    private readonly record struct ShadowView(
        Matrix4x4 ViewFromWorld,
        Matrix4x4 ClipFromView,
        FrustumPlanes Frustum,
        int Size,
        bool IsCascade,
        string Name
    )
    {
        public Matrix4x4 ClipFromWorld => ViewFromWorld * ClipFromView;

        /// <summary>
        /// The metres across a texel of the map, for the levels of detail of its casters: none for a cascade.
        /// </summary>
        public float TexelSize => IsCascade ? 0 : FinestTexel;
    }

    /// <summary>
    /// A face of a point light or the view of a spot light, and its index in the views that the culling gets; -1 when
    /// its kept map is not drawn in this frame.
    /// </summary>
    private readonly record struct LightFace(ShadowView View, int DrawIndex);

    /// <summary>
    /// What a kept map of a light was drawn with: a change to any of it draws the map again.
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
        uint Generation
    );

    /// <summary>
    /// The kept map of one light.
    /// </summary>
    private struct KeptLight
    {
        /// <summary>
        /// What the map holds; the default before the first draw.
        /// </summary>
        public LightKey Key;

        /// <summary>
        /// What the views step asked the map to hold in this frame.
        /// </summary>
        public LightKey Asked;

        /// <summary>
        /// Whether the views step asked for the map in this frame.
        /// </summary>
        public bool IsAsked;

        /// <summary>
        /// The frame count of the last frame whose draw step asked for the map.
        /// </summary>
        public uint Frame;

        /// <summary>
        /// The scene's count of the frames in which an instance moved, as of the last frame.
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

        public FrustumPlanes[] Frustums = [];

        public float[] TexelSizes = [];

        public GpuResource[] ReadArray = [];

        /// <summary>
        /// The rows of the sun's cascades that the GPU fits in this frame; none before its pass is ready.
        /// </summary>
        public GpuBuffer Fitted;

        /// <summary>
        /// Counts what makes each kept map out of date at once: a new world, and proxies that came or went.
        /// </summary>
        public uint Generation;

        /// <summary>
        /// Whether the last draw step had proxies to draw.
        /// </summary>
        public bool HadProxies;

        /// <summary>
        /// How many cascades <see cref="Fitted"/> holds.
        /// </summary>
        public int FittedCount => Fitted.IsNone ? 0 : CascadeCount;

        /// <summary>
        /// The views that are drawn in this frame, in the order of <see cref="CasterViews"/>.
        /// </summary>
        public List<ShadowView> Views { get; } = [];

        /// <summary>
        /// The index in <see cref="Faces"/> of the first face of each light of the scene, by its index; -1 for a light
        /// with no map.
        /// </summary>
        public List<int> LightViews { get; } = [];

        /// <summary>
        /// Each face of the lights that have a map.
        /// </summary>
        public List<LightFace> Faces { get; } = [];

        /// <summary>
        /// The kept map of each light: the point lights by their order, then the spot lights.
        /// </summary>
        public List<KeptLight> Kept { get; } = [];

        /// <summary>
        /// The map of each cascade, then of each of <see cref="Faces"/>.
        /// </summary>
        public List<GpuTexture> Maps { get; } = [];

        public List<GpuResource> Reads { get; } = [];
    }
}

/// <summary>
/// What the views step takes: the view, and the scene whose lights cast shadows.
/// </summary>
public readonly record struct ShadowInputs(RenderView View, GpuScene Scene);

/// <summary>
/// What the draw step takes: the view, the scene, the views of its lights, and the draws that the culling kept for
/// each.
/// </summary>
public readonly record struct ShadowDrawInputs(
    RenderView View,
    GpuScene Scene,
    CasterViews Views,
    DrawLists Draws,
    MeshProxies? Proxies
);

/// <summary>
/// What the surfaces step takes: the G-buffer of the view, the scene, the surfaces that the renderer drew, and
/// the maps, or none when the draw step drew none.
/// </summary>
public readonly record struct SurfaceShadowInputs(
    GBuffer GBuffer,
    GpuScene Scene,
    DrawnSurfaces Surfaces,
    DrawnShadowMaps? Maps
);

/// <summary>
/// The shadow maps of a view, which the draw step makes for the surfaces step: the constants that
/// <c>ShadowMaps/Shadows.slang</c> reads, with the cascades of the directional light, and what a pass that reads them
/// reads.
/// </summary>
public readonly record struct DrawnShadowMaps(GpuBuffer Constants, ReadOnlyMemory<GpuResource> Reads);
