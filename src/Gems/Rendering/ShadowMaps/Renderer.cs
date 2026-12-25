using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.ShadowMaps;

/// <summary>
/// The shadow maps of the point, spot and rect lights of each view, ported from Bevy: the views of the lights
/// that cast shadows, and their maps, drawn with what the culling kept for each.
/// </summary>
/// <remarks>
/// <para>
/// It has three render steps for each view. The views step takes the <see cref="CasterViews"/> that another gem made,
/// such as the cascades of the sun, and adds its views after them: the six cube faces of each point light, each spot
/// light, then the six cube faces of each rect light, in the order of the world's lights. The culling keeps what each
/// of them sees. The draw step draws each view's list into its map, and makes the <see cref="DrawnShadowMaps"/>. The
/// surfaces step writes the shadows of the maps at each surface into the renderer's
/// <see cref="SurfaceImages.LocalLightVisibility"/>, which a renderer's shading reads.
/// </para>
/// <para>
/// Each shadow view has a depth texture of its own, not a tile of an atlas: the GPU provider sets the viewport to the
/// whole target, and an indirect draw sets no scissor, so a tile would need its own clip in the vertex stage and a
/// clamp in each sample. The heap makes the id of a texture as cheap to pass as a tile's place. Render thread.
/// </para>
/// </remarks>
internal sealed class Renderer(ShadowMapsSettings settings, LightShadowSettings limits, Assets assets)
{
    private readonly CasterDepth _casterDepth = new(assets);

    private readonly ShaderEntry _surfaceShadows = ShaderEntry.Create(
        assets,
        "ShadowMaps/SurfaceShadows",
        "WriteSurfaceShadows"
    );

    // The indices of the lights that cast a shadow, kept so that a frame makes no new list.
    private readonly List<uint> _shadowed = [];

    // What each view holds of its shadows this frame, by its index.
    private readonly List<ViewShadows> _views = [];

    // The names of the resources, made once each, so that a frame formats no text.
    private readonly List<ResourceHandle<GpuTexture>> _pointMaps = [];

    private readonly List<ResourceHandle<GpuTexture>> _spotMaps = [];

    private readonly List<ResourceHandle<GpuBuffer>> _viewRows = [];

    private readonly List<ResourceHandle<GpuBuffer>> _drawConstants = [];

    /// <summary>
    /// The views step: the views of the lights that cast shadows, as Bevy's <c>prepare_lights</c> makes them, after
    /// the views that another gem made, such as the sun's.
    /// </summary>
    public CasterViews? RenderShadowViews(in RenderFrame frame, RenderGraph graph, in ShadowInputs input)
    {
        while (_views.Count <= frame.View)
        {
            _views.Add(new ViewShadows());
        }

        ViewShadows shadows = _views[frame.View];
        shadows.Views.Clear();
        shadows.FirstFaces.Clear();
        shadows.Faces.Clear();
        CasterViews casters = input.Casters ?? default;
        shadows.FirstList = DrawLists.FirstCasterList + casters.ClipFromWorld.Length;

        // With nothing that casts a shadow, no light needs a map. A capture view shares the camera's maps of the
        // lights, which do not follow the view (the draw step).
        if (!CasterDepth.HasCasters(input.World) || input.View.CaptureOf is not null)
            return casters;

        // Bevy's point_light_shadow_maps_count and spot_light_shadow_maps_count: the first lights of each kind that
        // cast shadows have a map. A point light has the six cube faces, in Bevy's order, and a spot light one view.
        // Magic: a rect light casts its shadow from its centre, so it is a point light here, and counts as one.
        int points = 0;
        int spots = 0;
        foreach (ref readonly GpuLight light in input.Lights.List.Span)
        {
            bool isSpot = light.IsSpot;
            int index = isSpot ? spots : points;
            int max = isSpot ? limits.MaxSpotMaps : limits.MaxPointMaps;
            if (!light.CastsShadows || index >= max)
            {
                shadows.FirstFaces.Add(-1);
                continue;
            }

            shadows.FirstFaces.Add(shadows.Faces.Count);
            int slot = isSpot ? limits.MaxPointMaps + index : index;
            int size = isSpot ? settings.SpotMapSize : settings.PointMapSize;
            Vector3 position = light.Position;
            float range = light.Range;
            int faces = isSpot ? 1 : CubeFaces.Count;

            // The maps of a light are drawn in this frame when one of them does not hold the light as it is now.
            LightKey key = GetKey(shadows, slot, light, size, input.World, input.Proxies.HasValue);
            int firstFace = shadows.Faces.Count;
            bool isDrawn = false;
            for (int face = 0; face < faces; face++)
            {
                ResourceHandle<GpuTexture> map = isSpot
                    ? GetId(_spotMaps, "Spot shadow map", index)
                    : GetId(_pointMaps, "Point shadow map", (index * faces) + face);
                isDrawn |= graph.GetKept(frame, CasterDepth.CreateTarget(map, size), key).IsStale;
                shadows.Faces.Add(new LightFace(map, size, -1, key));
            }

            // The culling gets the views of the light only when its kept maps are drawn in this frame. Only then are
            // their matrices and frustums made.
            for (int face = 0; isDrawn && face < faces; face++)
            {
                (Matrix4x4 viewFromWorld, Matrix4x4 clipFromView) = isSpot
                    ? LightViews.CreateSpotView(light)
                    : LightViews.CreateCubeFaceView(position, face);
                CollectionsMarshal.AsSpan(shadows.Faces)[firstFace + face] = shadows.Faces[firstFace + face] with
                {
                    DrawIndex = shadows.Views.Count,
                };
                shadows.Views.Add(
                    new ShadowView(
                        viewFromWorld,
                        clipFromView,
                        GpuFrustum.FromClipFromWorld(viewFromWorld * clipFromView).WithFar(viewFromWorld, range)
                    )
                );
            }

            if (isSpot)
                spots++;
            else
                points++;
        }

        return AddViews(shadows, casters);
    }

    /// <summary>
    /// The draw step: each shadow view's casters into its map, and the constants that the surfaces step reads.
    /// </summary>
    public DrawnShadowMaps? RenderShadowMaps(in RenderFrame frame, RenderGraph graph, in ShadowDrawInputs input)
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
        if (lightMaps is null || lightMaps.Faces.Count == 0)
            return null;

        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);
        GpuBuffer lightRows = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                ShadowMapsResources.ShadowLights,
                (long)lights.Length * Unsafe.SizeOf<GpuShadowLight>()
            )
        );

        // The map of each face of the lights. A kept map whose pass waits for a shader is drawn again in the next
        // frame, which the render graph tells.
        _casterDepth.FindFailedShaders(frame, graph, input.World, input.Draws);
        shadows.Maps.Clear();
        for (int i = 0; i < lightMaps.Faces.Count; i++)
        {
            if (isCapture)
            {
                shadows.Maps.Add(lightMaps.Maps[i]);

                continue;
            }

            if (!TryDrawShadowView(frame, graph, input, shadows, shadows.Faces[i], out GpuTexture map))
                return null;

            shadows.Maps.Add(map);
        }

        shadows.DrawnFrame = frame.Index;

        // The row of each clustered light: its cube faces or its spot map, or none.
        Span<GpuShadowLight> rows = graph.Upload<GpuShadowLight>(lightRows, lights.Length);
        ShadowConstants row = new() { Sampler = sampler, Lights = lightRows };
        GpuBuffer constants = graph.GetConstants(frame, ShadowMapsResources.ShadowConstants, row);
        if (frame.LacksResource)
            return null;

        for (int i = 0; i < lights.Length; i++)
        {
            rows[i] = default;
            int first = i < lightMaps.FirstFaces.Count ? lightMaps.FirstFaces[i] : -1;
            if (first < 0)
                continue;

            int faces = lights[i].IsSpot ? 1 : CubeFaces.Count;
            for (int face = 0; face < faces; face++)
            {
                rows[i].Faces[face] = shadows.Maps[first + face];
            }
        }

        shadows.Reads.Clear();
        shadows.Reads.Add(lightRows);
        foreach (GpuTexture map in shadows.Maps)
        {
            shadows.Reads.Add(map);
        }

        graph.Link(constants, CollectionsMarshal.AsSpan(shadows.Reads));

        return new DrawnShadowMaps(constants);
    }

    /// <summary>
    /// The surfaces step: the shadows of the maps, when a light casts one and they are drawn, at each surface of the
    /// view, into the image that the shading reads.
    /// </summary>
    public void RenderShadows(in RenderFrame frame, RenderGraph graph, in SurfaceShadowInputs input)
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

    // casters with the views that shadows draws in this frame after its own.
    private static CasterViews AddViews(ViewShadows shadows, in CasterViews casters)
    {
        int first = casters.ClipFromWorld.Length;
        int count = first + shadows.Views.Count;
        if (shadows.Views.Count == 0)
            return casters;

        if (shadows.ClipFromWorld.Length < count)
        {
            int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)count);
            shadows.ClipFromWorld = new Matrix4x4[capacity];
            shadows.Frustums = new GpuFrustum[capacity];
            shadows.TexelSizes = new float[capacity];
            shadows.Modes = new CullViewMode[capacity];
        }

        casters.ClipFromWorld.Span.CopyTo(shadows.ClipFromWorld);
        casters.Frustums.Span.CopyTo(shadows.Frustums);
        casters.TexelSizes.Span.CopyTo(shadows.TexelSizes);
        Array.Clear(shadows.Modes);
        casters.Modes.Span.CopyTo(shadows.Modes);
        for (int i = 0; i < shadows.Views.Count; i++)
        {
            shadows.ClipFromWorld[first + i] = shadows.Views[i].ClipFromWorld;
            shadows.Frustums[first + i] = shadows.Views[i].Frustum;
            shadows.TexelSizes[first + i] = 0;
            shadows.Modes[first + i] = CullViewMode.Finest;
        }

        return casters with
        {
            ClipFromWorld = shadows.ClipFromWorld.AsMemory(0, count),
            Frustums = shadows.Frustums.AsMemory(0, count),
            TexelSizes = shadows.TexelSizes.AsMemory(0, count),
            Modes = shadows.Modes.AsMemory(0, count),
        };
    }

    // The resource at index in ids, named as prefix and the
    // index, made the first time it is asked for.
    private static ResourceHandle<T> GetId<T>(List<ResourceHandle<T>> ids, string prefix, int index)
        where T : struct
    {
        while (ids.Count <= index)
        {
            ids.Add(new ResourceHandle<T>($"{prefix} {ids.Count}"));
        }

        return ids[index];
    }

    // What the map of the light in slot is made from in this frame: the light, the map's size,
    // the instances, the count of the frames in which an instance moved within the light's range, and whether the
    // culling of this frame has the proxies of the meshes, which the map draws with.
    private static LightKey GetKey(
        ViewShadows shadows,
        int slot,
        in GpuLight light,
        int size,
        in GpuWorld world,
        bool hasProxies
    )
    {
        while (shadows.Kept.Count <= slot)
        {
            shadows.Kept.Add(default);
        }

        ref KeptLight kept = ref CollectionsMarshal.AsSpan(shadows.Kept)[slot];
        Vector3 position = light.Position;
        float range = light.Range;
        if (world.TakeMoves(ref kept.MovedVersion, out bool isPlaceKnown))
        {
            Vector3 nearest = Vector3.Clamp(position, world.MovedMin, world.MovedMax);
            if (!isPlaceKnown || Vector3.DistanceSquared(nearest, position) <= range * range)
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
            hasProxies
        );
    }

    // Collects the indices of the world's lights that cast a shadow into _shadowed, in the order of the
    // world's lights: the points, the spots, then the rects. It returns how many of them are points.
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

    // Draws the casters that the culling kept for the shadow view of face into its kept map, with
    // CasterDepth. A kept map carries from frame to frame, and with a draw index of -1 it is not drawn.
    // Returns: False when the step stops, because an ask of the step failed.
    private bool TryDrawShadowView(
        in RenderFrame frame,
        RenderGraph graph,
        in ShadowDrawInputs input,
        ViewShadows shadows,
        in LightFace face,
        out GpuTexture map
    )
    {
        int index = face.DrawIndex;
        RenderView view = input.View;
        GpuWorld world = input.World;
        DrawLists draws = input.Draws;
        map = graph.GetKept(frame, CasterDepth.CreateTarget(face.Map, face.Size), face.Key).Resource;
        if (index < 0)
            return !frame.LacksResource;

        ShadowView shadowView = shadows.Views[index];
        // The draws read the shadow view as their view, and the world; the material's depth needs nothing else.
        GpuBuffer viewRow = graph.GetBuffer(
            frame,
            new BufferDescription(GetId(_viewRows, "Shadow view", index), Unsafe.SizeOf<GpuView>())
        );
        DrawConstants constants = new()
        {
            View = viewRow.Id,
            World = world.Constants.Id,
            InstanceSlots = draws.Slots.Id,
        };
        graph.Upload(
            viewRow,
            [
                GpuView.CreateStill(
                    shadowView.ViewFromWorld,
                    shadowView.ClipFromView,
                    shadowView.ClipFromWorld,
                    face.Size,
                    view.Exposure,
                    view.FrameCount
                ),
            ]
        );

        GpuBuffer drawConstants = graph.GetConstants(
            frame,
            GetId(_drawConstants, "Shadow draw constants", index),
            constants
        );
        if (frame.LacksResource)
            return false;

        // The lists of the views of the lights come after those of the views that the step took.
        _casterDepth.Draw(graph, world, draws, shadows.FirstList + index, map, drawConstants, viewRow, false, false);

        return true;
    }

    // One view of a light that is drawn in this frame: its matrices and its frustum.
    private readonly record struct ShadowView(Matrix4x4 ViewFromWorld, Matrix4x4 ClipFromView, GpuFrustum Frustum)
    {
        public Matrix4x4 ClipFromWorld => ViewFromWorld * ClipFromView;
    }

    // A face of a point or rect light or the view of a spot light: the name of its map, the texels along an edge of
    // the map, its index in the views that the step adds, which is -1 when its kept map is not drawn in this frame,
    // and what its kept map is made from.
    private readonly record struct LightFace(ResourceHandle<GpuTexture> Map, int Size, int DrawIndex, LightKey Key);

    // What a kept map of a light is made from: a change to any of it draws the map again.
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

    // What the step counts for the kept map of one light.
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

    // What a view holds of its shadows this frame, kept across frames so that a frame allocates nothing.
    private sealed class ViewShadows
    {
        public Matrix4x4[] ClipFromWorld = [];

        public GpuFrustum[] Frustums = [];

        public float[] TexelSizes = [];

        public CullViewMode[] Modes = [];

        /// <summary>
        /// The list of the draws of the first view that the step adds: after the lists of the views that it took.
        /// </summary>
        public int FirstList;

        /// <summary>
        /// The frame in which the draw step drew all of <see cref="Maps"/>, which a capture view shares; none before.
        /// </summary>
        public uint DrawnFrame = uint.MaxValue;

        /// <summary>
        /// The views that are drawn in this frame, in the order that the step adds them to <see cref="CasterViews"/>.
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
        /// The map of each of <see cref="Faces"/>.
        /// </summary>
        public List<GpuTexture> Maps { get; } = [];

        public List<Resource> Reads { get; } = [];
    }
}

/// <summary>
/// What the views step takes: the view, the world, its lights, which cast the shadows, the views that cast shadows
/// that another gem made, such as the sun's, which come first, and the proxies of the meshes, which the culling of this
/// frame gives the maps of the lights.
/// </summary>
internal readonly record struct ShadowInputs(
    RenderView View,
    GpuWorld World,
    WorldLights Lights,
    CasterViews? Casters,
    MeshProxies? Proxies
);

/// <summary>
/// What the draw step takes: the view, the world, its lights, their views, and the draws that the culling kept for
/// each. The step takes the views so that it does not run in a frame whose views step did not.
/// </summary>
internal readonly record struct ShadowDrawInputs(
    RenderView View,
    GpuWorld World,
    WorldLights Lights,
    CasterViews Views,
    DrawLists Draws
);

/// <summary>
/// What the surfaces step takes: the G-buffer of the view, which the renderer drew, the world's lights, and the maps,
/// or none when the draw step drew none.
/// </summary>
internal readonly record struct SurfaceShadowInputs(GBuffer GBuffer, WorldLights Lights, DrawnShadowMaps? Maps);
