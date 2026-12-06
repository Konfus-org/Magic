using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.ForwardRendering;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.ShadowMaps;

/// <summary>
/// The shadow maps of each view: the views of the lights that cast shadows, and their maps, drawn with what the
/// culling kept for each.
/// </summary>
/// <remarks>
/// <para>
/// It has two render steps for each view. The views step makes the <see cref="ShadowViews"/>: the cascades of the sun
/// for the view, then the six cube faces of each point light, then each spot light, in the order of the scene's
/// lights. The culling keeps what each of them sees. The draw step draws each view's list into its map, and makes the
/// <see cref="ForwardRendering.ShadowMaps"/> that the forward shading reads.
/// </para>
/// <para>
/// Each shadow view has a depth texture of its own, not a tile of an atlas: the GPU provider sets the viewport to the
/// whole target, and an indirect draw sets no scissor, so a tile would need its own clip in the vertex stage and a
/// clamp in each sample. The heap makes the id of a texture as cheap to pass as a tile's place. Render thread.
/// </para>
/// </remarks>
public sealed class Renderer
    : IRender<ShadowInputs, ShadowViews>,
        IRender<ShadowDrawInputs, ForwardRendering.ShadowMaps>
{
    /// <summary>
    /// A size of a map's texel in metres that is under the error of each level of detail but a mesh itself.
    /// </summary>
    private const float FinestTexel = 1e-6f;

    /// <summary>
    /// The passes that fit the cascades read each pixel of the depth at this step, in each direction: the twin of
    /// <c>PIXEL_STEP</c> in DepthBounds.slang and of <c>PARTITION_PIXEL_STEP</c> in SetupCascades.slang.
    /// </summary>
    private const int DepthPixelStep = 2;

    private readonly ShadowMapsSettings _settings;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _vertex;

    private readonly ShaderEntry _depthPixel;

    private readonly ShaderEntry _maskedDepthPixel;

    private readonly ShaderEntry _depthBounds;

    private readonly ShaderEntry _setupCascades;

    private readonly ShaderEntry _partitionBounds;

    private readonly ShaderEntry _tightenCascades;

    private readonly Dictionary<(ShaderTypeArgument, bool, bool), DrawShaders> _shaders = [];

    private readonly List<IndirectRange> _impostorRanges = [];

    /// <summary>
    /// What each view holds of its shadows this frame, by its index.
    /// </summary>
    private readonly List<ViewShadows> _views = [];

    private readonly IndirectRange[] _ranges = new IndirectRange[1];

    // The names of the resources, made once each, so that a frame formats no text.
    private readonly List<string> _cascadeNames = [];

    private readonly List<string> _pointNames = [];

    private readonly List<string> _spotNames = [];

    private readonly List<string> _viewRowNames = [];

    private readonly List<string> _drawConstantNames = [];

    internal Renderer(ShadowMapsSettings settings, AssetManager assets, IGraphicsApi gpu)
    {
        _settings = settings;
        _gpu = gpu;
        _vertex = PassShaders.GetEntry(assets, "ShadowMaps/DrawShadows", "DrawShadowVertex", ShaderStage.Vertex);
        _depthPixel = PassShaders.GetEntry(assets, "ForwardRendering/Prepass", "DrawDepthPixel", ShaderStage.Pixel);
        _maskedDepthPixel = PassShaders.GetEntry(
            assets,
            "ForwardRendering/Prepass",
            "DrawMaskedDepthPixel",
            ShaderStage.Pixel
        );
        _depthBounds = PassShaders.GetEntry(assets, "ShadowMaps/DepthBounds", "cs_depth_bounds");
        _setupCascades = PassShaders.GetEntry(assets, "ShadowMaps/SetupCascades", "cs_setup_cascades");
        _partitionBounds = PassShaders.GetEntry(assets, "ShadowMaps/SetupCascades", "cs_partition_bounds");
        _tightenCascades = PassShaders.GetEntry(assets, "ShadowMaps/SetupCascades", "cs_tighten_cascades");
    }

    /// <summary>
    /// The views step: the views of the lights that cast shadows, as Bevy's <c>prepare_lights</c> makes them.
    /// </summary>
    public ShadowViews? Render(in RenderFrame frame, RenderGraph graph, in ShadowInputs input)
    {
        while (_views.Count <= frame.View)
        {
            _views.Add(new ViewShadows());
        }

        ViewShadows shadows = _views[frame.View];
        shadows.Views.Clear();
        shadows.Cascades.Clear();
        shadows.LightViews.Clear();
        shadows.Faces.Clear();
        if (input.Scene.IsWorldNew)
            shadows.Generation++;
        shadows.Fitted = default;
        shadows.FittedCount = 0;
        if (input.Scene.Sun is { CastsShadows: true } sun)
        {
            AddCascades(shadows, input.View, sun);
            FitCascades(frame, graph, shadows, input.View, sun);
        }

        // Bevy's point_light_shadow_maps_count and spot_light_shadow_maps_count: the first lights of each kind that
        // cast shadows have a map.
        int points = 0;
        int spots = 0;
        foreach (SceneLight light in input.Scene.LightList.Span)
        {
            int first = -1;
            if (light.CastsShadows && light.IsSpot && spots < _settings.MaxSpotLightShadowMaps)
            {
                first = shadows.Faces.Count;
                int slot = _settings.MaxPointLightShadowMaps + spots;
                bool isDrawn = IsDrawn(shadows, slot, light, _settings.DirectionalShadowMapSize, input);
                AddSpot(shadows, light, spots++, isDrawn);
            }
            else if (light.CastsShadows && !light.IsSpot && points < _settings.MaxPointLightShadowMaps)
            {
                first = shadows.Faces.Count;
                bool isDrawn = IsDrawn(shadows, points, light, _settings.PointShadowMapSize, input);
                AddPoint(shadows, light, points++, isDrawn);
            }

            shadows.LightViews.Add(first);
        }

        // A map that is kept is drawn for more than this frame, so it holds each caster in its light's reach, not
        // only those whose shadow the camera sees now.
        int maskedCount = shadows.Cascades.Count;

        if (shadows.ClipFromWorld.Length < shadows.Views.Count)
        {
            int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)shadows.Views.Count);
            shadows.ClipFromWorld = new Matrix4x4[capacity];
            shadows.Frustums = new FrustumPlanes[capacity];
            shadows.TexelSizes = new float[capacity];
            shadows.MinCasterRadii = new float[capacity];
        }

        for (int i = 0; i < shadows.Views.Count; i++)
        {
            shadows.ClipFromWorld[i] = shadows.Views[i].ClipFromWorld;
            shadows.Frustums[i] = shadows.Views[i].Frustum;
            shadows.TexelSizes[i] = shadows.Views[i].TexelSize;
            shadows.MinCasterRadii[i] = shadows.Views[i].MinCasterRadius;
        }

        return new ShadowViews(
            shadows.ClipFromWorld.AsMemory(0, shadows.Views.Count),
            shadows.Frustums.AsMemory(0, shadows.Views.Count),
            shadows.TexelSizes.AsMemory(0, shadows.Views.Count),
            shadows.MinCasterRadii.AsMemory(0, shadows.Views.Count),
            shadows.Fitted,
            shadows.FittedCount,
            maskedCount
        );
    }

    /// <summary>
    /// The draw step: each shadow view's casters into its map, and the constants that the shading reads.
    /// </summary>
    public ForwardRendering.ShadowMaps? Render(in RenderFrame frame, RenderGraph graph, in ShadowDrawInputs input)
    {
        ViewShadows shadows = _views[frame.View];
        ReadOnlySpan<SceneLight> lights = input.Scene.LightList.Span;

        // With no view of a light, or nothing that casts a shadow, there is no map to draw, and every light is
        // unshadowed.
        if (input.Views.ClipFromWorld.IsEmpty || !HasCasters(input.Scene.Batches.Span))
            return null;

        ForwardView view = input.View;
        Result<GpuSampler> sampler = _gpu.GetSampler(new SamplerDescription { Wrap = TextureWrap.Clamp });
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
        int mapCount = shadows.Cascades.Count + shadows.Faces.Count;
        for (int i = 0; i < mapCount; i++)
        {
            bool isCascade = i < shadows.Cascades.Count;
            LightFace face = isCascade ? new LightFace(shadows.Views[i], i) : shadows.Faces[i - shadows.Cascades.Count];
            Result<GpuTexture> map = DrawShadowView(graph, input, face.View, face.DrawIndex, !isCascade);
            if (!map.Ok)
            {
                frame.Fail(RenderFailure.Pass, "A shadow map is not drawn", map.Error);

                return null;
            }

            shadows.Maps.Add(map.Value);
        }

        // The kept maps now hold what the views step asked for, when each of their passes ran: a pass whose shaders
        // are not built yet is left out, so its map is drawn again in the next frame. A map that was drawn without
        // the impostors, or with them, is drawn again when that changes.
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

        if (shadows.HadImpostors != input.Impostors.HasValue)
        {
            shadows.HadImpostors = input.Impostors.HasValue;
            shadows.Generation++;
        }

        // The row of each clustered light: its cube faces or its spot map, or none.
        Span<GpuShadowLight> rows = graph.Upload<GpuShadowLight>(lightRows.Value, lights.Length);
        ShadowConstants row = new()
        {
            Sampler = sampler.Value,
            Lights = lightRows.Value,
            FittedCascades = shadows.Fitted,
            FittedCount = (uint)shadows.FittedCount,
            IsSunPenumbraOn = _settings.IsSunPenumbraOn ? 1u : 0u,
        };
        for (int i = 0; i < shadows.Cascades.Count; i++)
        {
            row.Cascades[i] = shadows.Maps[i];
        }

        if ((rows.IsEmpty && !lights.IsEmpty) || !graph.Upload(constants.Value, [row]))
        {
            frame.Fail(RenderFailure.Resource, "The shadow maps were not made", "the upload ring has no room.");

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
                rows[i].Faces[face] = shadows.Maps[shadows.Cascades.Count + first + face];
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

        return new ForwardRendering.ShadowMaps(
            constants.Value,
            ToMemory(shadows.Reads, ref shadows.ReadArray),
            ToMemory(shadows.Cascades, ref shadows.CascadeArray)
        );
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
    /// The row of a shadow view, as the draws of its map read it. A light's view has no motion and no jitter, and the
    /// draws read no frustum.
    /// </summary>
    private static GpuView CreateViewRow(in ShadowView shadowView, in ForwardView view)
    {
        Matrix4x4.Invert(shadowView.ClipFromWorld, out Matrix4x4 worldFromClip);
        Matrix4x4.Invert(shadowView.ViewFromWorld, out Matrix4x4 worldFromView);
        Matrix4x4.Invert(shadowView.ClipFromView, out Matrix4x4 viewFromClip);

        return new GpuView
        {
            ClipFromWorld = shadowView.ClipFromWorld,
            UnjitteredClipFromWorld = shadowView.ClipFromWorld,
            WorldFromClip = worldFromClip,
            WorldFromView = worldFromView,
            ViewFromWorld = shadowView.ViewFromWorld,
            ClipFromView = shadowView.ClipFromView,
            ViewFromClip = viewFromClip,
            PreviousViewFromWorld = shadowView.ViewFromWorld,
            PreviousClipFromWorld = shadowView.ClipFromWorld,
            PreviousUnjitteredClipFromWorld = shadowView.ClipFromWorld,
            PreviousClipFromView = shadowView.ClipFromView,
            WorldPosition = worldFromView.Translation,
            Exposure = view.Exposure,
            Viewport = new Vector4(0, 0, shadowView.Size, shadowView.Size),
            FrameCount = view.FrameCount,
        };
    }

    /// <summary>
    /// Adds a face of a light, and its view for the culling when its map is drawn in this frame.
    /// </summary>
    private static void AddFace(ViewShadows shadows, in ShadowView view, bool isDrawn)
    {
        shadows.Faces.Add(new LightFace(view, isDrawn ? shadows.Views.Count : -1));
        if (isDrawn)
            shadows.Views.Add(view);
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

        return input.Impostors is not { } impostors
            || _gpu.GetState(impostors.Vertex, impostors.DepthPixel) == GpuState.Ready;
    }

    /// <summary>
    /// The cascades of the sun for the view, as <c>build_directional_light_cascades</c> makes them.
    /// </summary>
    private void AddCascades(ViewShadows shadows, in ForwardView view, in SceneSun sun)
    {
        int count = Math.Clamp(_settings.CascadeCount, 1, Cascades.MaxCascades);
        Span<int> sizes = stackalloc int[count];
        for (int i = 0; i < count; i++)
        {
            sizes[i] =
                i >= _settings.FirstFarCascade ? _settings.FarCascadeShadowMapSize : _settings.DirectionalShadowMapSize;
        }

        // The static bounds. The GPU fits the cascades to this frame's depth in place of them (FitCascades); these hold
        // until its pass is ready.
        Span<float> bounds = stackalloc float[count];
        Span<Cascade> cascades = stackalloc Cascade[count];
        Cascades.CalculateCascadeBounds(bounds, _settings.FirstCascadeFarBound, _settings.MaximumDistance);
        Cascades.Build(
            cascades,
            bounds,
            _settings.MinimumDistance,
            sizes,
            sun.DirectionToLight,
            view.Matrices,
            view.Size.Width / (float)view.Size.Height,
            sun.ShadowDepthBias,
            sun.ShadowNormalBias,
            _settings.SunCasterReach
        );
        for (int i = 0; i < count; i++)
        {
            Cascade cascade = cascades[i];
            shadows.Cascades.Add(new DirectionalCascade(cascade.ClipFromWorld, cascade.TexelSize, bounds[i]));
            shadows.Views.Add(
                new ShadowView(
                    cascade.CascadeFromWorld,
                    cascade.ClipFromCascade,
                    cascade.ClipFromWorld,
                    FrustumPlanes.FromClipFromWorld(cascade.ClipFromWorld).WithoutNear(),
                    cascade.TexelSize,
                    // Unreal Engine's r.Shadow.RadiusThreshold: a part of the cascade's radius.
                    _settings.CasterRadiusThreshold
                        * cascade.TexelSize
                        * sizes[i]
                        / 2,
                    sizes[i],
                    true,
                    GetName(_cascadeNames, "Cascade shadow map", i)
                )
            );
        }
    }

    /// <summary>
    /// Fits the sun's cascades on the GPU to the depth of this frame's whole prepass, as MJP's Shadows sample fits them
    /// in <c>Shadows/SetupShadows.hlsl</c>: the depth reduction of Sample Distribution Shadow Maps, then each cascade
    /// and its view row from it, in <see cref="ForwardStages.ShadowSetup"/>. The culling and the maps of the cascades
    /// read what it writes in the same frame, so a sudden move of the camera finds every surface in a cascade.
    /// </summary>
    /// <remarks>
    /// With <see cref="ShadowMapsSettings.FitsCascadesToDepth"/> off it splits the static bounds on the GPU too.
    /// </remarks>
    private void FitCascades(
        in RenderFrame frame,
        RenderGraph graph,
        ViewShadows shadows,
        in ForwardView view,
        in SceneSun sun
    )
    {
        int count = shadows.Cascades.Count;
        if (
            count == 0
            || _gpu.GetState(_depthBounds) != GpuState.Ready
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
            new BufferDescription("Fitted cascades", Cascades.MaxCascades * Marshal.SizeOf<FittedCascade>()),
            view.Index
        );
        Result<GpuBuffer> setup = _gpu.GetBuffer(
            new BufferDescription("Cascade setup", Marshal.SizeOf<CascadeSetup>()),
            view.Index
        );
        Result<GpuBuffer> partitions = _gpu.GetBuffer(
            new BufferDescription("Cascade partition bounds", Cascades.MaxCascades * 6 * sizeof(uint)),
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
            MinimumDistance = _settings.MinimumDistance,
            MaximumDistance = _settings.MaximumDistance,
            FirstCascadeFarBound = _settings.FirstCascadeFarBound,
            CascadeCount = (uint)count,
            CasterRadiusThreshold = _settings.CasterRadiusThreshold,
            OverlapProportion = Cascades.OverlapProportion,
            Exposure = view.Exposure,
            FrameCount = view.FrameCount,
            FitsToDepth = _settings.FitsCascadesToDepth ? 1u : 0u,
            View = view.View,
            Depth = view.Depth,
            Partitions = partitions.Value,
            ShadowDepthBias = sun.ShadowDepthBias,
            ShadowNormalBias = sun.ShadowNormalBias,
            CasterReach = _settings.SunCasterReach,
        };
        Span<GpuResource> written = stackalloc GpuResource[Cascades.MaxCascades + 1];
        written[0] = fitted.Value;
        for (int i = 0; i < count; i++)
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
            row.TextureSizes[i] = shadows.Views[i].Size;
            written[i + 1] = viewRow.Value;
        }

        // Each partition's box starts empty: its min at the largest order-keeping uint and its max at the least.
        Span<uint> empty = stackalloc uint[Cascades.MaxCascades * 6];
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
            frame.Fail(RenderFailure.Resource, "The sun's cascades were not fitted", "the upload ring has no room.");

            return;
        }

        int steppedWidth = (view.Size.Width + DepthPixelStep - 1) / DepthPixelStep;
        int steppedHeight = (view.Size.Height + DepthPixelStep - 1) / DepthPixelStep;
        graph
            .Compute(
                "Shadow depth bounds",
                _depthBounds,
                new GpuConstants(view.Depth.Id, bounds.Value.Id, BitConverter.SingleToUInt32Bits(view.Matrices.Near)),
                ForwardStages.ShadowSetup
            )
            .Reads(view.Depth)
            .Writes(bounds.Value)
            .DispatchOver(steppedWidth, steppedHeight);
        graph
            .Compute("Fit cascades", _setupCascades, new GpuConstants(setup.Value.Id), ForwardStages.ShadowSetup)
            .Reads(setup.Value, bounds.Value)
            .Writes(written[..(count + 1)])
            .Dispatch(1);
        graph
            .Compute(
                "Cascade partition bounds",
                _partitionBounds,
                new GpuConstants(setup.Value.Id),
                ForwardStages.ShadowSetup
            )
            .Reads(setup.Value, fitted.Value, view.View, view.Depth)
            .Writes(partitions.Value)
            .DispatchOver(steppedWidth, steppedHeight);
        graph
            .Compute("Tighten cascades", _tightenCascades, new GpuConstants(setup.Value.Id), ForwardStages.ShadowSetup)
            .Reads(setup.Value, partitions.Value)
            .Writes(written[..(count + 1)])
            .Dispatch(1);
        shadows.Fitted = fitted.Value;
        shadows.FittedCount = count;
    }

    /// <summary>
    /// The six cube faces of a point light, in Bevy's order.
    /// </summary>
    private void AddPoint(ViewShadows shadows, in SceneLight light, int index, bool isDrawn)
    {
        for (int face = 0; face < LightViews.CubeFaceCount; face++)
        {
            (Matrix4x4 viewFromWorld, Matrix4x4 clipFromView) = LightViews.CreateCubeFaceView(light.Position, face);
            AddFace(
                shadows,
                new ShadowView(
                    viewFromWorld,
                    clipFromView,
                    viewFromWorld * clipFromView,
                    FrustumPlanes.FromClipFromWorld(viewFromWorld * clipFromView).WithFar(viewFromWorld, light.Range),
                    FinestTexel,
                    0,
                    _settings.PointShadowMapSize,
                    false,
                    GetName(_pointNames, "Point shadow map", (index * LightViews.CubeFaceCount) + face)
                ),
                isDrawn
            );
        }
    }

    /// <summary>
    /// The view of a spot light, at the size of the sun's cascades, as Bevy's.
    /// </summary>
    private void AddSpot(ViewShadows shadows, in SceneLight light, int index, bool isDrawn)
    {
        (Matrix4x4 viewFromWorld, Matrix4x4 clipFromView) = LightViews.CreateSpotView(light);
        AddFace(
            shadows,
            new ShadowView(
                viewFromWorld,
                clipFromView,
                viewFromWorld * clipFromView,
                FrustumPlanes.FromClipFromWorld(viewFromWorld * clipFromView).WithFar(viewFromWorld, light.Range),
                FinestTexel,
                0,
                _settings.DirectionalShadowMapSize,
                false,
                GetName(_spotNames, "Spot shadow map", index)
            ),
            isDrawn
        );
    }

    /// <summary>
    /// Draws the casters that the culling kept for the <paramref name="index"/>th shadow view into its map: each batch
    /// that casts shadows with its material's depth, the first clearing the map. A kept map carries from frame to
    /// frame, and with an <paramref name="index"/> of -1 it is not drawn.
    /// </summary>
    private Result<GpuTexture> DrawShadowView(
        RenderGraph graph,
        in ShadowDrawInputs input,
        in ShadowView shadowView,
        int index,
        bool isKept
    )
    {
        ForwardView view = input.View;
        GpuScene scene = input.Scene;
        DrawLists draws = input.Draws;
        TextureDescription description = new(
            shadowView.Name,
            shadowView.Size,
            shadowView.Size,
            GpuFormat.D32Sfloat,
            TextureUsages.DepthTarget | TextureUsages.Sampled
        );
        Result<GpuTexture> map = isKept
            ? _gpu.GetTexture(description, view.Index)
            : _gpu.GetTransientTexture(description, view.Index);
        if (index < 0)
            return map;

        Result<GpuBuffer> viewRow = _gpu.GetBuffer(
            new BufferDescription(GetName(_viewRowNames, "Shadow view", index), Marshal.SizeOf<GpuView>()),
            view.Index
        );
        Result<GpuBuffer> drawConstants = _gpu.GetBuffer(
            new BufferDescription(
                GetName(_drawConstantNames, "Shadow draw constants", index),
                Marshal.SizeOf<ForwardConstants>()
            ),
            view.Index
        );
        Result found = Result.FindFailure(map, viewRow, drawConstants);
        if (!found.Ok)
            return Result.Failure(found.Error);

        // The draws read the shadow view as their view, and the scene; the material's depth needs nothing else.
        ForwardConstants constants = new()
        {
            View = viewRow.Value.Id,
            Scene = scene.Constants.Id,
            FrameCount = view.FrameCount,
            InstanceSlots = draws.Slots.Id,
        };
        if (
            !graph.Upload(viewRow.Value, [CreateViewRow(shadowView, view)])
            || !graph.Upload(drawConstants.Value, [constants])
        )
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
            _ranges[0] = draws.GetRange(DrawLists.FirstShadowList + index, i, batch);
            graph
                .Draw(
                    batch.Phase == BatchPhase.Masked ? "Shadow map masked" : "Shadow map",
                    GetShaders(batch, shadowView.IsUnclippedDepth),
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget { Texture = map.Value, Load = load },
                    },
                    header,
                    ForwardStages.Shadows
                )
                .Reads(reads)
                .Indirect(draws.Arguments, draws.Counts)
                .DrawIndexedIndirectCount(draws.Indices, draws.Arguments, draws.Counts, _ranges);
        }

        if (input.Impostors is { } impostors)
            DrawImpostors(graph, input, impostors, shadowView, index, map.Value, isCleared, reads, drawConstants.Value);

        return map;
    }

    /// <summary>
    /// Draws the impostors of the casters that the culling kept for the <paramref name="index"/>th shadow view, as
    /// their atlases cut them out, in one pass over the impostor draws of the batches that cast shadows.
    /// </summary>
    private void DrawImpostors(
        RenderGraph graph,
        in ShadowDrawInputs input,
        in Impostors impostors,
        in ShadowView shadowView,
        int index,
        GpuTexture map,
        bool isCleared,
        ReadOnlySpan<GpuResource> reads,
        GpuBuffer drawConstants
    )
    {
        DrawLists draws = input.Draws;
        ReadOnlySpan<SceneBatch> batches = input.Scene.Batches.Span;
        _impostorRanges.Clear();
        for (int i = 0; i < batches.Length; i++)
        {
            if (batches[i].CastsShadows && batches[i].Phase is BatchPhase.Opaque or BatchPhase.Masked)
                _impostorRanges.Add(draws.GetImpostorRange(DrawLists.FirstShadowList + index, i));
        }

        if (_impostorRanges.Count == 0)
            return;

        DrawShaders shaders = new(impostors.Vertex, impostors.DepthPixel)
        {
            Depth = DepthMode.TestAndWrite,
            Cull = CullMode.None,
            DepthClamp = shadowView.IsUnclippedDepth,
        };
        graph
            .Draw(
                "Shadow map impostors",
                shaders,
                new GpuRenderTargets
                {
                    Depth = new GpuTarget { Texture = map, Load = isCleared ? TargetLoad.Keep : TargetLoad.Clear },
                },
                new GpuConstants(drawConstants.Id, impostors.Table.Id),
                ForwardStages.Shadows
            )
            .Reads(reads)
            .Reads(impostors.Table)
            .Reads(impostors.Reads.Span)
            .Indirect(draws.ImpostorArguments, draws.ImpostorCounts)
            .DrawIndirectCount(
                draws.ImpostorArguments,
                draws.ImpostorCounts,
                CollectionsMarshal.AsSpan(_impostorRanges)
            );
    }

    /// <summary>
    /// The shaders of a batch's shadow draws: Bevy's shadow pipeline, which culls as the material's prepass does. Only a
    /// masked batch evaluates its material, to cut out its shadow; the others share one pixel stage that does nothing.
    /// The cascades of the sun clamp their depth, as Bevy's <c>UNCLIPPED_DEPTH_ORTHO</c>.
    /// </summary>
    private DrawShaders GetShaders(in SceneBatch batch, bool isUnclippedDepth)
    {
        bool isMasked = batch.Phase == BatchPhase.Masked;
        (ShaderTypeArgument, bool, bool) key = (
            isMasked ? batch.Material : default,
            batch.IsDoubleSided,
            isUnclippedDepth
        );
        if (_shaders.TryGetValue(key, out DrawShaders shaders))
            return shaders;

        ShaderEntry pixel = isMasked ? _maskedDepthPixel with { TypeArguments = [batch.Material] } : _depthPixel;
        shaders = new DrawShaders(_vertex, pixel)
        {
            Depth = DepthMode.TestAndWrite,
            Cull = batch.IsDoubleSided ? CullMode.None : CullMode.Back,
            DepthClamp = isUnclippedDepth,
        };
        _shaders[key] = shaders;

        return shaders;
    }

    /// <summary>
    /// One view of a light: its matrices, the texels along an edge of its map, and the map's name.
    /// </summary>
    private readonly record struct ShadowView(
        Matrix4x4 ViewFromWorld,
        Matrix4x4 ClipFromView,
        Matrix4x4 ClipFromWorld,
        FrustumPlanes Frustum,
        float TexelSize,
        float MinCasterRadius,
        int Size,
        bool IsUnclippedDepth,
        string Name
    );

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

        public float[] MinCasterRadii = [];

        public GpuResource[] ReadArray = [];

        public DirectionalCascade[] CascadeArray = [];

        /// <summary>
        /// The rows of the sun's cascades that the GPU fits in this frame; none before its pass is ready.
        /// </summary>
        public GpuBuffer Fitted;

        /// <summary>
        /// How many cascades <see cref="Fitted"/> holds.
        /// </summary>
        public int FittedCount;

        /// <summary>
        /// Counts what makes each kept map out of date at once: a new world, and impostors that came or went.
        /// </summary>
        public uint Generation;

        /// <summary>
        /// Whether the last draw step had impostors to draw.
        /// </summary>
        public bool HadImpostors;

        /// <summary>
        /// The views that are drawn in this frame, in the order of <see cref="ShadowViews"/>.
        /// </summary>
        public List<ShadowView> Views { get; } = [];

        /// <summary>
        /// The cascades of the sun, the first of <see cref="Views"/>.
        /// </summary>
        public List<DirectionalCascade> Cascades { get; } = [];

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
public readonly record struct ShadowInputs(ForwardView View, GpuScene Scene);

/// <summary>
/// What the draw step takes: the view, the scene, the views of its lights, and the draws that the culling kept for
/// each.
/// </summary>
public readonly record struct ShadowDrawInputs(
    ForwardView View,
    GpuScene Scene,
    ShadowViews Views,
    DrawLists Draws,
    Impostors? Impostors
);
