using System.Numerics;
using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.SkyOcclusion;

/// <summary>
/// The part of the sky that each surface sees, from the World Ambient Occlusion of Assassin's Creed.
/// </summary>
/// <remarks>
/// <para>
/// The sources are the talks of Wronski, "Assassin's Creed 4: Black Flag: Lighting, Weather and Atmospheric Effects",
/// Ubisoft, Digital Dragons 2014, slides 41 to 43
/// (https://bartwronski.com/wp-content/uploads/2014/05/assassin_s-creed-4-digital-dragons-2014-no_notes.pdf),
/// and of St-Amour, "Rendering Assassin's Creed III", GDC 2013
/// (https://www.gdcvault.com/play/1017710/Rendering-Assassin-s-Creed). The depth of the world from
/// above, blurred, gives the height of what covers each point, and the sky's light fades under it. The gem writes the
/// part of the sky into the image <see cref="SurfaceImages.EnvironmentVisibility"/>, which the shading reads.
/// </para>
/// <para>
/// The talk renders the depth from above offline, for a static world. Here it is drawn around the camera, through the
/// culling, as the sun's cascades are, and drawn again when the camera moves
/// <see cref="SkyOcclusionSettings.RedrawDistance"/> from where
/// it was drawn, when the world's instances are replaced or change in count, when an instance moves within the map,
/// or when the render graph tells that the map does not hold its heights, such as after a flush. Between redraws the
/// map keeps its heights, and the views feature gives the culling no view. A redraw is whole only when each draw of the
/// depths ran: a frame can leave one out, such as while its pipeline builds, and the map is then drawn again in the
/// next frame. The talk gives no numbers, so they are Magic's, in <see cref="SkyOcclusionSettings"/>.
/// </para>
/// </remarks>
internal sealed class Renderer
{
    // The strips of rows that a move of an instance bakes the horizons in, and how many of them each frame bakes. The
    // bake is the dearest pass of a redraw, so a move that redraws the map each frame spends 1/4 of it each frame.
    private const int BakeStrips = 4;

    private const int BakeStripsPerFrame = 1;

    // The least texels along a side of the map, so that each strip has a row. A power of two, as the size is.
    private const int MinSize = 8;

    // The most texels along a side of the map. Magic's own value: a map of that size takes over 1 GB.
    private const int MaxSize = 8192;

    // The stage of the passes that write the sky's visibility of the surfaces: after
    // DeferredStage.Lighting, where the other gems write the image, and before the light pass. So the
    // gem reads their writes, in any order of the gems.
    private static readonly RenderStage _visibilityStage = new(80);

    private readonly float _above;

    private readonly float _depthRange;

    private readonly float _redrawDistance;

    // The metres of the settings that the shaders read, read when the gem is made.
    private readonly SkyOcclusionConstants _metres;

    private readonly SkyOcclusionSettings _settings;

    private readonly DepthShaders _depthShaders;

    private readonly ShaderEntry _blurX;

    private readonly ShaderEntry _blurY;

    private readonly ShaderEntry _bakeHorizons;

    private readonly ShaderEntry _screenVisibility;

    private readonly ShaderEntry _skyVisibility;

    // What each view holds of its view from above this frame, by its index.
    private readonly List<ViewState> _views = [];

    public Renderer(SkyOcclusionSettings settings, Assets assets)
    {
        _settings = settings;
        _above = settings.HeightAbove;
        _depthRange = settings.HeightRange;
        _redrawDistance = settings.RedrawDistance;
        _metres = new SkyOcclusionConstants
        {
            NormalOffset = settings.NormalOffset,
            Falloff = settings.Falloff,
            UnderBias = settings.UnderBias,
            HorizonReach = settings.HorizonReach,
            MinOwnSlopeUp = settings.MinOwnSlopeUp,
        };
        _depthShaders = new DepthShaders(
            assets,
            ShaderEntry.Create(assets, "SkyOcclusion/DrawHeights", "DrawHeightsVertex", ShaderStage.Vertex)
        );
        _blurX = ShaderEntry.Create(assets, "SkyOcclusion/BlurHeights", "BlurHeightsX");
        _blurY = ShaderEntry.Create(assets, "SkyOcclusion/BlurHeights", "BlurHeightsY");
        _bakeHorizons = ShaderEntry.Create(assets, "SkyOcclusion/BakeHorizons", "BakeHorizons");
        _screenVisibility = ShaderEntry.Create(assets, "SkyOcclusion/ScreenVisibility", "WriteScreenVisibility");
        _skyVisibility = ShaderEntry.Create(assets, "SkyOcclusion/ScreenVisibility", "WriteSkyVisibility");
    }

    /// <summary>
    /// The views feature: the view from above, centered on the camera at whole texels.
    /// </summary>
    /// <remarks>
    /// The whole texels keep the map from swimming as the camera moves.
    /// </remarks>
    /// <returns>The view, or none when the map keeps what it drew.</returns>
    public AuxiliaryViews? RenderTopView(in RenderFrame frame, RenderGraph graph, in SkyOcclusionViewInputs input)
    {
        // A capture view stands at its camera and reads the camera's map (the draw feature).
        if (input.View.CaptureOf is not null)
            return default(AuxiliaryViews);

        ViewState state = GetState(frame.View);
        Vector3 camera = input.View.Matrices.Position;
        GpuWorld world = input.World;
        // An instance that moved outside the map leaves its heights as they are.
        if (world.TakeMoves(ref state.MovedVersion, out bool isPlaceKnown))
        {
            Vector2 mapMin = GetTopView(state).WorldMin;
            Vector2 mapMax = mapMin + new Vector2(state.Map.Extent);
            bool isInMap =
                world.MovedMax.X >= mapMin.X
                && world.MovedMin.X <= mapMax.X
                && world.MovedMax.Z >= mapMin.Y
                && world.MovedMin.Z <= mapMax.Y;
            if (!isPlaceKnown || isInMap)
                state.Moves++;
        }

        if (Vector3.Distance(camera, state.DrawnCamera) >= _redrawDistance)
            state.Recenters++;

        state.Map = new MapKey(
            (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(_settings.Size, MinSize, MaxSize)),
            Math.Max(_settings.Extent, 1),
            world.InstanceCount,
            world.InstancesVersion,
            state.Moves,
            state.Recenters
        );
        if (!GetMaps(frame, graph, state.Map).IsStale)
            return default(AuxiliaryViews);

        // A map that is drawn again is centered on the camera, also while its draws wait for a shader.
        state.DrawnCamera = camera;
        TopView top = GetTopView(state);
        Matrix4x4 clipFromWorld = top.ViewFromWorld * top.ClipFromView;
        state.ClipFromWorld[0] = clipFromWorld;

        // Without its top: what is higher than the top of the view is drawn at the top, as the depth is clamped.
        state.Frustums[0] = GpuFrustum.FromClipFromWorld(clipFromWorld).WithoutNear();
        state.TexelSizes[0] = state.Map.Extent / state.Map.Size;

        return new AuxiliaryViews(state.ClipFromWorld, state.Frustums, state.TexelSizes);
    }

    /// <summary>
    /// The draw feature: the maps of the heights from above, and the part of the sky that each surface of the view
    /// sees.
    /// </summary>
    /// <remarks>
    /// The maps are the depth from above, its heights blurred and their horizons. The part of the sky goes into the
    /// image that the shading reads. A capture view draws no map: it reads the map of its camera's view, which drew
    /// before it.
    /// </remarks>
    public void RenderOcclusion(in RenderFrame frame, RenderGraph graph, in SkyOcclusionSurfaceInputs input)
    {
        DrawShaders depthShaders = GetShaders(default);
        int? owner = input.GBuffer.View.CaptureOf;
        ViewState state = GetState(owner ?? frame.View);
        if (
            !graph.IsReady(
                frame,
                depthShaders.Vertex,
                depthShaders.Pixel,
                _blurX,
                _blurY,
                _bakeHorizons,
                _screenVisibility,
                _skyVisibility
            )
        )
        {
            return;
        }

        if (owner is not null && state.DrawnFrame != frame.Index)
            return;

        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        GpuWorld world = input.World;
        DrawLists draws = input.Draws;
        // The size and the extent that the views feature made the map from this frame: a setting that changes between
        // the two features takes effect in the next frame.
        int size = state.Map.Size;

        // The same maps as the views feature got in this frame, so the map is stale here when that feature gave its
        // view. A capture view gets the maps of its camera's view, which that view drew.
        Maps maps = GetMaps(owner is { } ownerView ? frame.ForView(ownerView) : frame, graph, state.Map);
        bool isRedrawn = maps.IsStale && owner is null;

        // A texel of the half-size map stands for 2 by 2 pixels of the view.
        int screenWidth = (view.Size.Width + 1) / 2;
        int screenHeight = (view.Size.Height + 1) / 2;
        GpuTexture screenVisibility = graph.GetTexture(
            frame,
            new TextureDescription(
                SkyOcclusionResources.ScreenVisibility,
                screenWidth,
                screenHeight,
                GpuFormat.R16G16Sfloat
            )
        );
        TopView top = GetTopView(state);
        SkyOcclusionConstants occlusion = _metres with
        {
            Heights = maps.Heights,
            SolidHeights = maps.SolidHeights,
            HeightFilter = graph.GetSampler(frame, Samplers.LinearClamp),
            WorldMin = top.WorldMin,
            InverseExtent = 1 / state.Map.Extent,
            RawSolidHeights = maps.RawSolidHeights,
            Size = (uint)size,
            HorizonsFirst = maps.HorizonsFirst,
            HorizonsLast = maps.HorizonsLast,
            ScreenVisibility = screenVisibility,
        };
        GpuBuffer occlusionConstants = graph.GetConstants(
            frame,
            SkyOcclusionResources.SkyOcclusionConstants,
            occlusion
        );
        ScreenVisibilityConstants screen = new()
        {
            View = view.Row,
            Depth = gbuffer.Depth,
            Occlusion = occlusionConstants,
            Output = screenVisibility,
            Normal = gbuffer.Normal,
            Layers = gbuffer.Layers,
        };
        GpuBuffer screenConstants = graph.GetConstants(frame, SkyOcclusionResources.ScreenVisibilityConstants, screen);
        ReadOnlySpan<Resource> reads =
        [
            occlusionConstants,
            maps.Heights,
            maps.SolidHeights,
            maps.RawSolidHeights,
            maps.HorizonsFirst,
            maps.HorizonsLast,
            screenVisibility,
        ];

        // The textures, the constants and the passes of a redraw: a map that is kept has none.
        if (isRedrawn)
        {
            TextureDescription depthMap = new(
                SkyOcclusionResources.Depth,
                size,
                size,
                GpuFormat.D32Sfloat,
                TextureUsages.DepthTarget | TextureUsages.Sampled
            );
            GpuTexture depth = graph.GetTexture(frame, depthMap);
            GpuTexture across = graph.GetTexture(
                frame,
                new TextureDescription(SkyOcclusionResources.HeightsAcross, size, size, GpuFormat.R32Sfloat)
            );
            GpuTexture solidDepth = graph.GetTexture(
                frame,
                depthMap with
                {
                    Handle = SkyOcclusionResources.SolidDepth,
                }
            );
            GpuBuffer viewRow = graph.GetConstants(
                frame,
                SkyOcclusionResources.View,
                GpuView.CreateStill(
                    top.ViewFromWorld,
                    top.ClipFromView,
                    state.ClipFromWorld[0],
                    size,
                    view.Exposure,
                    view.FrameIndex
                )
            );
            DrawConstants constants = new()
            {
                View = viewRow.Id,
                World = world.Constants.Id,
                InstanceSlots = draws.Slots.Id,
            };
            GpuBuffer drawConstants = graph.GetConstants(frame, SkyOcclusionResources.DrawConstants, constants);
            BlurHeightsConstants blur = new()
            {
                Depth = depth,
                Across = across,
                Heights = maps.Heights,
                Raw = GpuTexture.None,
                Size = (uint)size,
                Top = top.Top,
                DepthRange = _depthRange,
            };
            GpuBuffer blurConstants = graph.GetConstants(frame, SkyOcclusionResources.BlurHeightsConstants, blur);
            BlurHeightsConstants solidBlur = blur with
            {
                Depth = solidDepth,
                Heights = maps.SolidHeights,
                Raw = maps.RawSolidHeights,
            };
            GpuBuffer solidBlurConstants = graph.GetConstants(
                frame,
                SkyOcclusionResources.BlurSolidHeightsConstants,
                solidBlur
            );
            if (frame.LacksResource)
                return;

            // The heights of everything, and of the solid surfaces alone: a porous surface fades from the solid
            // surfaces to everything, and the march reads the solid surfaces before the blur.
            DrawHeights(graph, input, depth, viewRow, drawConstants, false);
            BlurHeights(graph, blurConstants, depth, across, maps.Heights, GpuTexture.None, size);
            DrawHeights(graph, input, solidDepth, viewRow, drawConstants, true);
            BlurHeights(graph, solidBlurConstants, solidDepth, across, maps.SolidHeights, maps.RawSolidHeights, size);
            // The horizons of each texel in the open, which a point in the open reads in place of a march of its own.
            // A map that is new or moved bakes them all now. The heights of a move of an instance leave them old, and
            // the strips below bake them again, one in each frame.
            if (maps.AreHorizonsStale)
            {
                BakeHorizons(graph, occlusionConstants, maps, size, 0, size);
                state.OldStrips = 0;
            }
            else
            {
                state.OldStrips = (1u << BakeStrips) - 1;
            }
        }

        if (frame.LacksResource)
            return;

        for (int baked = 0; owner is null && baked < BakeStripsPerFrame && state.OldStrips != 0; baked++)
        {
            int strip = state.NextStrip;
            while ((state.OldStrips & (1u << strip)) == 0)
            {
                strip = (strip + 1) % BakeStrips;
            }

            int rows = (size + BakeStrips - 1) / BakeStrips;
            int first = strip * rows;
            BakeHorizons(graph, occlusionConstants, maps, size, first, Math.Min(rows, size - first));
            state.OldStrips &= ~(1u << strip);
            state.NextStrip = (strip + 1) % BakeStrips;
        }

        if (owner is null)
            state.DrawnFrame = frame.Index;

        // The half-size map of the part of the sky that each solid surface of the view sees, from the depths of the
        // prepass and the maps. Then the part of the sky that each surface of the view sees, the transparency's layers
        // too, goes into the image that the shading reads. The half-size pass reads what the earlier writes of the
        // image left, to skip the surfaces that they leave none of the sky's light. The full pass multiplies into them.
        ImageRef earlier = graph.ReadEarlier(frame, SurfaceImages.EnvironmentVisibility, view.Size);
        ImageRef image = graph.Write(frame, SurfaceImages.EnvironmentVisibility, view.Size);
        if (earlier.IsNone || image.IsNone)
            return;

        graph
            .Compute(
                "Write screen visibility",
                _screenVisibility,
                new GpuConstants(screenConstants.Id, earlier.Table.Id, earlier.Slot, earlier.Write),
                _visibilityStage
            )
            .Reads(screenConstants, view.Row, gbuffer.Depth, gbuffer.Normal)
            .Reads(reads[..6])
            .Writes(reads[6])
            .Writes(earlier)
            .DispatchOver(screenWidth, screenHeight);

        graph
            .Compute(
                "Write sky visibility",
                _skyVisibility,
                new GpuConstants(screenConstants.Id, image.Table.Id, image.Slot, image.Write),
                _visibilityStage
            )
            .Reads(screenConstants, view.Row, gbuffer.Depth, gbuffer.Normal)
            .Reads(reads)
            .Reads(gbuffer.Layers)
            .Writes(image)
            .DispatchOver(view.Size.Width, view.Size.Height);
    }

    // Gets the maps that stay between redraws, made from map. They are stale when one of them does
    // not hold what the passes make from it.
    // The blurs make the maps from the depths of a redraw, and they run also in a frame that leaves out a draw of a
    // depth, such as while the draw's pipeline builds. The graph then gives the maps as stale in the next frame,
    // because a pass that made them read what a pass left out makes.
    private static Maps GetMaps(in RenderFrame frame, RenderGraph graph, in MapKey map)
    {
        int size = map.Size;
        TextureDescription heightMap = new(SkyOcclusionResources.Heights, size, size, GpuFormat.R32Sfloat);
        TextureDescription horizonMap = new(
            SkyOcclusionResources.HorizonsFirst,
            size,
            size,
            GpuFormat.R16G16B16A16Sfloat
        );
        Kept<GpuTexture> heights = graph.GetKept(frame, heightMap, map);
        Kept<GpuTexture> solidHeights = graph.GetKept(
            frame,
            heightMap with
            {
                Handle = SkyOcclusionResources.SolidHeights,
            },
            map
        );
        Kept<GpuTexture> rawSolidHeights = graph.GetKept(
            frame,
            heightMap with
            {
                Handle = SkyOcclusionResources.RawSolidHeights,
            },
            map
        );
        // The horizons do not depend on the count of the moves: a move bakes them again in strips (the draw feature).
        MapKey horizonKey = map with
        {
            Moves = 0,
        };
        Kept<GpuTexture> horizonsFirst = graph.GetKept(frame, horizonMap, horizonKey);
        Kept<GpuTexture> horizonsLast = graph.GetKept(
            frame,
            horizonMap with
            {
                Handle = SkyOcclusionResources.HorizonsLast,
            },
            horizonKey
        );

        return new Maps(
            heights.Resource,
            solidHeights.Resource,
            rawSolidHeights.Resource,
            horizonsFirst.Resource,
            horizonsLast.Resource,
            heights.IsStale
                || solidHeights.IsStale
                || rawSolidHeights.IsStale
                || horizonsFirst.IsStale
                || horizonsLast.IsStale,
            horizonsFirst.IsStale || horizonsLast.IsStale
        );
    }

    // Bakes the horizons of the rows from first on, as many as rows, of a map that is size texels across.
    private void BakeHorizons(
        RenderGraph graph,
        GpuBuffer occlusionConstants,
        in Maps maps,
        int size,
        int first,
        int rows
    ) =>
        graph
            .Compute(
                "Bake horizons",
                _bakeHorizons,
                new GpuConstants(occlusionConstants.Id, (uint)first),
                DeferredStage.Lighting
            )
            .Reads(occlusionConstants, maps.RawSolidHeights)
            .Writes(maps.HorizonsFirst, maps.HorizonsLast)
            .DispatchOver(size, rows);

    // Turns a depth from above into world heights, and blurs them along x and then along y. The pass along x also
    // keeps the heights as they are in raw, unless it is GpuTexture.None.
    private void BlurHeights(
        RenderGraph graph,
        GpuBuffer blurConstants,
        GpuTexture depth,
        GpuTexture across,
        GpuTexture heights,
        GpuTexture raw,
        int size
    )
    {
        graph
            .Compute("Blur heights across", _blurX, new GpuConstants(blurConstants.Id), DeferredStage.Lighting)
            .Reads(blurConstants, depth)
            .Writes(across, raw)
            .DispatchOver(size, size);
        graph
            .Compute("Blur heights down", _blurY, new GpuConstants(blurConstants.Id), DeferredStage.Lighting)
            .Reads(blurConstants, across)
            .Writes(heights)
            .DispatchOver(size, size);
    }

    // Draws the opaque and masked batches that the culling kept for the view from above into its depth, the first
    // clearing it, or with isSolidOnly those whose material is not porous. The talk renders the
    // world's depth whole, so both sides of each face draw.
    private void DrawHeights(
        RenderGraph graph,
        in SkyOcclusionSurfaceInputs input,
        GpuTexture depth,
        GpuBuffer viewRow,
        GpuBuffer drawConstants,
        bool isSolidOnly
    )
    {
        GpuWorld world = input.World;
        DrawLists draws = input.Draws;
        int list = draws.FirstAuxiliaryList;
        // The header's y tells the vertex stage to drop the porous instances.
        GpuConstants header = new(drawConstants.Id, isSolidOnly ? 1u : 0u);
        ReadOnlySpan<DrawBatch> batches = world.Batches.Span;
        bool isCleared = false;
        for (int i = 0; i < batches.Length; i++)
        {
            DrawBatch batch = batches[i];
            if (batch.Phase is not (BatchPhase.Opaque or BatchPhase.Masked))
                continue;

            TargetLoad load = isCleared ? TargetLoad.Keep : TargetLoad.Clear;
            isCleared = true;
            graph
                .Draw(
                    batch.Phase == BatchPhase.Masked ? "Draw masked heights" : "Draw heights",
                    GetShaders(batch),
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget { Texture = depth, Load = load },
                    },
                    header,
                    CullStage.LightViews
                )
                .Reads(drawConstants, viewRow, draws.Slots)
                .Reads(world.Constants)
                .DrawBatch(draws, list, i, batch);
        }

        // With no batch to draw, the depth is still cleared, so that nothing covers any point.
        if (!isCleared)
        {
            graph
                .Draw(
                    "Clear heights",
                    GetShaders(default),
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget { Texture = depth, Load = TargetLoad.Clear },
                    },
                    header,
                    CullStage.LightViews
                )
                .DrawIndexed(draws.Indices, []);
        }
    }

    // The shaders of a batch's draws: both sides of each triangle, with the depth clamped.
    private DrawShaders GetShaders(in DrawBatch batch) => _depthShaders.Get(batch, CullMode.None, true);

    // The view from above that the map of state was drawn with: around DrawnCamera, at whole texels.
    private TopView GetTopView(ViewState state)
    {
        float extent = state.Map.Extent;
        float texel = extent / state.Map.Size;
        Vector3 camera = state.DrawnCamera;
        Vector2 center = new(MathF.Floor(camera.X / texel) * texel, MathF.Floor(camera.Z / texel) * texel);
        float top = camera.Y + _above;

        // The view looks down: its x is the world's x, its y the world's z and its z down. Row vectors, so the rows of
        // the view's rotation are the world's axes in it.
        Matrix4x4 viewFromWorld = new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, -center.X, -center.Y, top, 1);

        // Orthographic and reversed, as the sun's cascades: 1 at the top, 0 at the bottom.
        Matrix4x4 clipFromView = new(2 / extent, 0, 0, 0, 0, 2 / extent, 0, 0, 0, 0, -1 / _depthRange, 0, 0, 0, 1, 1);

        return new TopView(viewFromWorld, clipFromView, center - new Vector2(extent / 2), top);
    }

    private ViewState GetState(int view)
    {
        while (_views.Count <= view)
        {
            _views.Add(new ViewState());
        }

        return _views[view];
    }

    // The view from above of a map: its matrices, the corner of the map with the least x and z, and the height of its
    // top.
    private readonly record struct TopView(
        Matrix4x4 ViewFromWorld,
        Matrix4x4 ClipFromView,
        Vector2 WorldMin,
        float Top
    );

    // What a map is made from: the settings, the instances, the count of the frames in which an instance moved
    // within the map, and the count of the times that the camera moved far from where the map was drawn. A change
    // to any of them draws the map again.
    private readonly record struct MapKey(
        int Size,
        float Extent,
        int InstanceCount,
        uint InstancesVersion,
        uint Moves,
        uint Recenters
    );

    // The maps that stay between redraws, whether one of them is stale, and whether one of the two maps of the horizons
    // is, which bakes all the horizons again (AreHorizonsStale).
    private readonly record struct Maps(
        GpuTexture Heights,
        GpuTexture SolidHeights,
        GpuTexture RawSolidHeights,
        GpuTexture HorizonsFirst,
        GpuTexture HorizonsLast,
        bool IsStale,
        bool AreHorizonsStale
    );

    // What a view holds of its view from above, kept across frames so that a frame allocates nothing.
    private sealed class ViewState
    {
        public readonly Matrix4x4[] ClipFromWorld = new Matrix4x4[1];

        public readonly GpuFrustum[] Frustums = new GpuFrustum[1];

        public readonly float[] TexelSizes = new float[1];

        // What the views feature made the map from this frame.
        public MapKey Map;

        // The frame in which the draw feature last had its maps, which a capture view of the frame shares; none before.
        public uint DrawnFrame = uint.MaxValue;

        // The camera's position when the views feature last gave the view of a draw.
        public Vector3 DrawnCamera;

        // Counts the times that the camera moved SkyOcclusionSettings.RedrawDistance from DrawnCamera.
        public uint Recenters;

        // The world's count of the frames in which an instance moved, as of the last frame.
        public uint MovedVersion;

        // Counts the frames in which an instance moved within the map.
        public uint Moves;

        // The strips of horizons that the heights of a move left old, and where the next frame looks for one to bake.
        public uint OldStrips;

        public int NextStrip;
    }
}

/// <summary>
/// What the views feature takes for each view: the view, and the world whose instances the map holds.
/// </summary>
internal readonly record struct SkyOcclusionViewInputs(RenderView View, GpuWorld World);

/// <summary>
/// What the draw feature takes for each view: its G-buffer, the world, the view from above, and the draws for that
/// view.
/// </summary>
/// <remarks>
/// The draws are those that the culling kept for the view from above. The renderer drew the G-buffer, with the
/// transparency's layers. The feature takes the view from above so that it does not run in a frame whose views feature
/// did not.
/// </remarks>
internal readonly record struct SkyOcclusionSurfaceInputs(
    GBuffer GBuffer,
    GpuWorld World,
    AuxiliaryViews Views,
    DrawLists Draws
);
