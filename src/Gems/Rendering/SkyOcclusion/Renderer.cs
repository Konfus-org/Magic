using System.Numerics;
using System.Runtime.CompilerServices;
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

namespace Magic.SkyOcclusion;

/// <summary>
/// The World Ambient Occlusion of Assassin's Creed (Wronski, "Assassin's Creed 4: Black Flag: Lighting, Weather and
/// Atmospheric Effects", Ubisoft, 2014, slides 41 to 43; St-Amour, "Rendering Assassin's Creed III", GDC 2013): the
/// depth of the world from above, blurred, gives the height of what covers each point, and the sky's light fades under
/// it. The gem writes the part of the sky that each surface sees into the image
/// <see cref="SurfaceImages.EnvironmentVisibility"/>, which the shading reads.
/// </summary>
/// <remarks>
/// The talk renders the depth from above offline, for a static world. Here it is drawn around the camera, through the
/// culling, as the sun's cascades are, and drawn again when the camera moves
/// <see cref="SkyOcclusionSettings.RedrawDistance"/> from where
/// it was drawn, when the world's instances are replaced or change in count, when an instance moves within the map,
/// or when the render graph tells that the map does not hold its heights, such as after a flush. Between redraws the
/// map keeps its heights, and the views step gives the culling no view. A redraw is whole only when each draw of the
/// depths ran: a frame can leave one out, such as while its pipeline builds, and the map is then drawn again in the
/// next frame. The talk gives no numbers, so they are Magic's, in <see cref="SkyOcclusionSettings"/>.
/// </remarks>
public sealed class Renderer : IRender<SkyOcclusionViewInputs, AuxiliaryViews>, IRenderFrom<SkyOcclusionInputs>
{
    // The strips of rows that a move of an instance bakes the horizons in, and how many of them each frame bakes. The
    // bake is the dearest pass of a redraw, so a move that redraws the map each frame spends 1/4 of it each frame.
    private const int BakeStrips = 4;

    private const int BakeStripsPerFrame = 1;

    /// <summary>
    /// The stage of the passes that write the sky's visibility of the surfaces: after
    /// <see cref="DeferredStage.Lighting"/>, where the other gems write the image, and before the light pass. So the
    /// gem reads their writes, in any order of the gems.
    /// </summary>
    private static readonly RenderStage _visibilityStage = new(80);

    /// <inheritdoc cref="SkyOcclusionSettings.HeightAbove"/>
    private readonly float _above;

    /// <inheritdoc cref="SkyOcclusionSettings.HeightRange"/>
    private readonly float _depthRange;

    /// <inheritdoc cref="SkyOcclusionSettings.RedrawDistance"/>
    private readonly float _redrawDistance;

    /// <summary>
    /// The metres of the settings that the shaders read, read when the gem is made.
    /// </summary>
    private readonly SkyOcclusionConstants _metres;

    private readonly SkyOcclusionSettings _settings;

    private readonly DepthShaders _depthShaders;

    private readonly ShaderEntry _blurX;

    private readonly ShaderEntry _blurY;

    private readonly ShaderEntry _bakeHorizons;

    private readonly ShaderEntry _screenVisibility;

    private readonly ShaderEntry _skyVisibility;

    /// <summary>
    /// What each view holds of its view from above this frame, by its index.
    /// </summary>
    private readonly List<ViewState> _views = [];

    internal Renderer(SkyOcclusionSettings settings, Assets assets)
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
            OwnSlopeLeastUp = settings.OwnSlopeLeastUp,
        };
        _depthShaders = new DepthShaders(
            assets,
            ShaderEntry.Create(assets, "SkyOcclusion/DrawHeights", "DrawHeightVertex", ShaderStage.Vertex)
        );
        _blurX = ShaderEntry.Create(assets, "SkyOcclusion/BlurHeights", "BlurHeightsX");
        _blurY = ShaderEntry.Create(assets, "SkyOcclusion/BlurHeights", "BlurHeightsY");
        _bakeHorizons = ShaderEntry.Create(assets, "SkyOcclusion/BakeHorizons", "BakeHorizons");
        _screenVisibility = ShaderEntry.Create(assets, "SkyOcclusion/ScreenVisibility", "WriteScreenVisibility");
        _skyVisibility = ShaderEntry.Create(assets, "SkyOcclusion/ScreenVisibility", "WriteSkyVisibility");
    }

    /// <summary>
    /// The views step: the view from above, centred on the camera at whole texels so that the map does not swim as the
    /// camera moves. With no view when the map keeps what it drew.
    /// </summary>
    public AuxiliaryViews? Render(in RenderFrame frame, RenderGraph graph, in SkyOcclusionViewInputs input)
    {
        // A capture view stands at its camera and reads the camera's map (the draw step).
        if (input.View.CaptureOf is not null)
            return default(AuxiliaryViews);

        ViewState state = GetState(frame.View);
        float extent = _settings.Extent;
        float texel = extent / _settings.Size;
        Vector3 camera = input.View.Matrices.Position;
        GpuWorld world = input.World;
        // An instance that moved outside the map leaves its heights as they are.
        if (world.TakeMoves(ref state.MovedVersion, out bool isPlaceKnown))
        {
            Vector2 mapMax = state.WorldMin + new Vector2(state.Extent);
            bool isInMap =
                world.MovedMax.X >= state.WorldMin.X
                && world.MovedMin.X <= mapMax.X
                && world.MovedMax.Z >= state.WorldMin.Y
                && world.MovedMin.Z <= mapMax.Y;
            if (!isPlaceKnown || isInMap)
                state.MovesInMap++;
        }

        if (Vector3.Distance(camera, state.DrawnCamera) >= _redrawDistance)
            state.Recentres++;

        state.Map = new DrawnMap(
            _settings.Size,
            extent,
            world.InstanceCount,
            world.InstancesVersion,
            state.MovesInMap,
            state.Recentres
        );
        if (!GetMaps(frame, graph, state.Map).IsStale)
            return default(AuxiliaryViews);

        // A map that is drawn again is centred on the camera, also while its draws wait for a shader.
        state.DrawnCamera = camera;
        Vector2 center = new(MathF.Floor(camera.X / texel) * texel, MathF.Floor(camera.Z / texel) * texel);
        float top = camera.Y + _above;

        // The view looks down: its x is the world's x, its y the world's z and its z down. Row vectors, so the rows of
        // the view's rotation are the world's axes in it.
        Matrix4x4 viewFromWorld = new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, -center.X, -center.Y, top, 1);

        // Orthographic and reversed, as the sun's cascades: 1 at the top, 0 at the bottom.
        Matrix4x4 clipFromView = new(2 / extent, 0, 0, 0, 0, 2 / extent, 0, 0, 0, 0, -1 / _depthRange, 0, 0, 0, 1, 1);
        Matrix4x4 clipFromWorld = viewFromWorld * clipFromView;
        state.ViewFromWorld = viewFromWorld;
        state.ClipFromView = clipFromView;
        state.ClipFromWorld[0] = clipFromWorld;

        // Without its top: what is higher than the top of the view is drawn at the top, as the depth is clamped.
        state.Frustums[0] = GpuFrustum.FromClipFromWorld(clipFromWorld).WithoutNear();
        state.TexelSizes[0] = texel;
        state.WorldMin = center - new Vector2(extent / 2);
        state.Extent = extent;
        state.Top = top;

        return new AuxiliaryViews(state.ClipFromWorld, state.Frustums, state.TexelSizes);
    }

    /// <summary>
    /// The draw step: the depth from above, its heights blurred and their horizons, and the part of the sky that each
    /// surface of the view sees, in the image that the shading reads. A capture view draws no map: it reads the map of
    /// its camera's view, which drew before it.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in SkyOcclusionInputs input)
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
            return;

        if (owner is not null && state.MappedFrame != frame.Index)
            return;

        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        GpuWorld world = input.World;
        DrawLists draws = input.Draws;
        // The size and the extent that the views step made the map from this frame: a setting that changes between the
        // two steps takes effect in the next frame.
        int size = state.Map.Size;
        TextureDescription heightMap = new(
            SkyOcclusionResources.SkyOcclusionHeightsAcross,
            size,
            size,
            GpuFormat.R32Sfloat
        );

        // The same maps as the views step got in this frame, so the map is stale here when that step gave its view. A
        // capture view gets the maps of its camera's view, which that view drew.
        Maps maps = GetMaps(owner is { } ownerView ? frame.ForView(ownerView) : frame, graph, state.Map);
        bool isRedrawn = maps.IsStale && owner is null;

        // The textures and the buffers of a redraw: a map that is kept asks for none.
        GpuTexture depth = GpuTexture.None;
        GpuTexture across = GpuTexture.None;
        GpuTexture solidDepth = GpuTexture.None;
        GpuBuffer viewRow = GpuBuffer.None;
        GpuBuffer drawConstants = GpuBuffer.None;
        GpuBuffer blurConstants = GpuBuffer.None;
        GpuBuffer solidBlurConstants = GpuBuffer.None;
        if (isRedrawn)
        {
            TextureDescription depthMap = new(
                SkyOcclusionResources.SkyOcclusionDepth,
                size,
                size,
                GpuFormat.D32Sfloat,
                TextureUsages.DepthTarget | TextureUsages.Sampled
            );
            depth = graph.GetTexture(frame, depthMap);
            across = graph.GetTexture(frame, heightMap);
            solidDepth = graph.GetTexture(frame, depthMap with { Id = SkyOcclusionResources.SkyOcclusionSolidDepth });
            viewRow = graph.GetBuffer(
                frame,
                new BufferDescription(SkyOcclusionResources.SkyOcclusionView, Unsafe.SizeOf<GpuView>())
            );
            drawConstants = graph.GetBuffer(
                frame,
                new BufferDescription(SkyOcclusionResources.SkyOcclusionDrawConstants, Unsafe.SizeOf<DrawConstants>())
            );
            blurConstants = graph.GetBuffer(
                frame,
                new BufferDescription(
                    SkyOcclusionResources.SkyOcclusionBlurConstants,
                    Unsafe.SizeOf<BlurHeightsConstants>()
                )
            );
            solidBlurConstants = graph.GetBuffer(
                frame,
                new BufferDescription(
                    SkyOcclusionResources.SkyOcclusionSolidBlurConstants,
                    Unsafe.SizeOf<BlurHeightsConstants>()
                )
            );
        }
        GpuTexture heights = maps.Heights;
        GpuTexture solidHeights = maps.SolidHeights;
        GpuTexture rawSolidHeights = maps.RawSolidHeights;
        GpuTexture horizonsFirst = maps.HorizonsFirst;
        GpuTexture horizonsLast = maps.HorizonsLast;

        // A texel of the half-size map stands for 2 by 2 pixels of the view.
        int screenWidth = (view.Size.Width + 1) / 2;
        int screenHeight = (view.Size.Height + 1) / 2;
        GpuTexture screenVisibility = graph.GetTexture(
            frame,
            new TextureDescription(
                SkyOcclusionResources.SkyOcclusionScreenVisibility,
                screenWidth,
                screenHeight,
                GpuFormat.R16G16Sfloat
            )
        );
        SkyOcclusionConstants occlusion = _metres with
        {
            Heights = heights.Id,
            SolidHeights = solidHeights.Id,
            HeightFilter = graph.GetSampler(frame, Samplers.LinearClamp).Id,
            WorldMin = state.WorldMin,
            InverseExtent = 1 / state.Map.Extent,
            RawSolidHeights = rawSolidHeights.Id,
            Size = (uint)size,
            HorizonsFirst = horizonsFirst.Id,
            HorizonsLast = horizonsLast.Id,
            ScreenVisibility = screenVisibility.Id,
        };
        GpuBuffer occlusionConstants = graph.GetConstants(
            frame,
            SkyOcclusionResources.SkyOcclusionConstants,
            occlusion
        );
        ScreenVisibilityConstants screen = new()
        {
            View = view.Row.Id,
            Depth = gbuffer.Depth.Id,
            Occlusion = occlusionConstants.Id,
            Target = screenVisibility.Id,
            Normal = gbuffer.Normal.Id,
            Layers = gbuffer.Layers.Id,
        };
        GpuBuffer screenConstants = graph.GetConstants(frame, SkyOcclusionResources.SkyVisibilityConstants, screen);
        ReadOnlySpan<Resource> reads =
        [
            occlusionConstants,
            heights,
            solidHeights,
            rawSolidHeights,
            horizonsFirst,
            horizonsLast,
            screenVisibility,
        ];

        // A map that is drawn again sends the constants of its draws. A map that is kept sends none.
        if (isRedrawn)
        {
            DrawConstants constants = new()
            {
                View = viewRow.Id,
                World = world.Constants.Id,
                InstanceSlots = draws.Slots.Id,
            };
            BlurHeightsConstants blur = new()
            {
                Depth = depth.Id,
                Across = across.Id,
                Heights = heights.Id,
                Raw = 0,
                Size = (uint)size,
                Top = state.Top,
                DepthRange = _depthRange,
            };
            BlurHeightsConstants solidBlur = blur with
            {
                Depth = solidDepth.Id,
                Heights = solidHeights.Id,
                Raw = rawSolidHeights.Id,
            };
            graph.Upload(
                viewRow,
                [
                    GpuView.CreateStill(
                        state.ViewFromWorld,
                        state.ClipFromView,
                        state.ClipFromWorld[0],
                        size,
                        view.Exposure,
                        view.FrameCount
                    ),
                ]
            );
            graph.Upload(drawConstants, [constants]);
            graph.Upload(blurConstants, [blur]);
            graph.Upload(solidBlurConstants, [solidBlur]);
        }

        if (frame.LacksResource)
            return;

        if (isRedrawn)
        {
            // The heights of everything, and of the solid surfaces alone: a porous surface fades from the solid
            // surfaces to everything, and the march reads the solid surfaces before the blur.
            DrawHeights(graph, input, depth, viewRow, drawConstants, false);
            Blur(graph, blurConstants, depth, across, heights, GpuTexture.None, size);
            DrawHeights(graph, input, solidDepth, viewRow, drawConstants, true);
            Blur(graph, solidBlurConstants, solidDepth, across, solidHeights, rawSolidHeights, size);
            // The horizons of each texel in the open, which a point in the open reads in place of a march of its own.
            // A map that is new or moved bakes them all now. The heights of a move of an instance leave them old, and
            // the strips below bake them again, one in each frame.
            if (maps.AreHorizonsStale)
            {
                BakeHorizons(graph, occlusionConstants, rawSolidHeights, horizonsFirst, horizonsLast, size, 0, size);
                state.OldStrips = 0;
            }
            else
            {
                state.OldStrips = (1u << BakeStrips) - 1;
            }
        }

        for (int baked = 0; owner is null && baked < BakeStripsPerFrame && state.OldStrips != 0; baked++)
        {
            int strip = state.NextStrip;
            while ((state.OldStrips & (1u << strip)) == 0)
            {
                strip = (strip + 1) % BakeStrips;
            }

            int rows = (size + BakeStrips - 1) / BakeStrips;
            int first = strip * rows;
            BakeHorizons(
                graph,
                occlusionConstants,
                rawSolidHeights,
                horizonsFirst,
                horizonsLast,
                size,
                first,
                Math.Min(rows, size - first)
            );
            state.OldStrips &= ~(1u << strip);
            state.NextStrip = (strip + 1) % BakeStrips;
        }

        if (owner is null)
            state.MappedFrame = frame.Index;

        // The half-size map of the part of the sky that each solid surface of the view sees, from the depths of the
        // prepass and the maps. Then the part of the sky that each surface of the view sees, the transparency's layers
        // too, goes into the image that the shading reads. The half-size pass reads what the earlier writes of the
        // image left, to skip the surfaces that they leave none of the sky's light. The full pass multiplies into them.
        ImageRef earlier = graph.ReadEarlier(SurfaceImages.EnvironmentVisibility, view.Size);
        ImageRef image = graph.Write(SurfaceImages.EnvironmentVisibility, view.Size);
        if (earlier.IsNone || image.IsNone)
            return;

        graph
            .Compute(
                "Screen sky visibility",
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
                "Sky visibility of the surfaces",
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

    /// <summary>
    /// Gets the maps that stay between redraws, made from <paramref name="map"/>. They are stale when one of them does
    /// not hold what the passes make from it.
    /// </summary>
    /// <remarks>
    /// The blurs make the maps from the depths of a redraw, and they run also in a frame that leaves out a draw of a
    /// depth, such as while the draw's pipeline builds. The graph then gives the maps as stale in the next frame,
    /// because a pass that made them read what a pass left out makes.
    /// </remarks>
    private static Maps GetMaps(in RenderFrame frame, RenderGraph graph, in DrawnMap map)
    {
        int size = map.Size;
        TextureDescription heightMap = new(SkyOcclusionResources.SkyOcclusionHeights, size, size, GpuFormat.R32Sfloat);
        TextureDescription horizonMap = new(
            SkyOcclusionResources.SkyOcclusionHorizonsFirst,
            size,
            size,
            GpuFormat.R16G16B16A16Sfloat
        );
        Kept<GpuTexture> heights = graph.GetKept(frame, heightMap, map);
        Kept<GpuTexture> solidHeights = graph.GetKept(
            frame,
            heightMap with
            {
                Id = SkyOcclusionResources.SkyOcclusionSolidHeights,
            },
            map
        );
        Kept<GpuTexture> rawSolidHeights = graph.GetKept(
            frame,
            heightMap with
            {
                Id = SkyOcclusionResources.SkyOcclusionRawSolidHeights,
            },
            map
        );
        // The horizons do not depend on the count of the moves: a move bakes them again in strips (the draw step).
        DrawnMap horizonKey = map with
        {
            MovesInMap = 0,
        };
        Kept<GpuTexture> horizonsFirst = graph.GetKept(frame, horizonMap, horizonKey);
        Kept<GpuTexture> horizonsLast = graph.GetKept(
            frame,
            horizonMap with
            {
                Id = SkyOcclusionResources.SkyOcclusionHorizonsLast,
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
        GpuTexture rawSolidHeights,
        GpuTexture horizonsFirst,
        GpuTexture horizonsLast,
        int size,
        int first,
        int rows
    ) =>
        graph
            .Compute(
                "Sky occlusion horizons",
                _bakeHorizons,
                new GpuConstants(occlusionConstants.Id, (uint)first),
                DeferredStage.Lighting
            )
            .Reads(occlusionConstants, rawSolidHeights)
            .Writes(horizonsFirst, horizonsLast)
            .DispatchOver(size, rows);

    /// <summary>
    /// Turns a depth from above into world heights, and blurs them along x and then along y. The pass along x also
    /// keeps the heights as they are in <paramref name="raw"/>, unless it is <see cref="GpuTexture.None"/>.
    /// </summary>
    private void Blur(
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
            .Compute("Sky occlusion blur across", _blurX, new GpuConstants(blurConstants.Id), DeferredStage.Lighting)
            .Reads(blurConstants, depth)
            .Writes(across, raw)
            .DispatchOver(size, size);
        graph
            .Compute("Sky occlusion blur down", _blurY, new GpuConstants(blurConstants.Id), DeferredStage.Lighting)
            .Reads(blurConstants, across)
            .Writes(heights)
            .DispatchOver(size, size);
    }

    /// <summary>
    /// Draws the opaque and masked batches that the culling kept for the view from above into its depth, the first
    /// clearing it, or with <paramref name="isSolidOnly"/> those whose material is not porous. The talk renders the
    /// world's depth whole, so both sides of each face draw.
    /// </summary>
    private void DrawHeights(
        RenderGraph graph,
        in SkyOcclusionInputs input,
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
                    batch.Phase == BatchPhase.Masked ? "Sky occlusion depth masked" : "Sky occlusion depth",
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
                    "Sky occlusion depth clear",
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

    /// <summary>
    /// The shaders of a batch's draws: both sides of each triangle, with the depth clamped.
    /// </summary>
    private DrawShaders GetShaders(in DrawBatch batch) => _depthShaders.Get(batch, CullMode.None, true);

    private ViewState GetState(int view)
    {
        while (_views.Count <= view)
        {
            _views.Add(new ViewState());
        }

        return _views[view];
    }

    /// <summary>
    /// What a map is made from: the settings, the instances, the count of the frames in which an instance moved
    /// within the map, and the count of the times that the camera moved far from where the map was drawn. A change
    /// to any of them draws the map again.
    /// </summary>
    private readonly record struct DrawnMap(
        int Size,
        float Extent,
        int InstanceCount,
        uint InstancesVersion,
        uint MovesInMap,
        uint Recentres
    );

    /// <summary>
    /// The maps that stay between redraws, the two depths of a redraw, which are none between redraws, and whether one
    /// of them is stale.
    /// </summary>
    private readonly record struct Maps(
        GpuTexture Heights,
        GpuTexture SolidHeights,
        GpuTexture RawSolidHeights,
        GpuTexture HorizonsFirst,
        GpuTexture HorizonsLast,
        bool IsStale,
        bool AreHorizonsStale
    );

    /// <summary>
    /// What a view holds of its view from above, kept across frames so that a frame allocates nothing.
    /// </summary>
    private sealed class ViewState
    {
        public readonly Matrix4x4[] ClipFromWorld = new Matrix4x4[1];

        public readonly GpuFrustum[] Frustums = new GpuFrustum[1];

        public readonly float[] TexelSizes = new float[1];

        public Matrix4x4 ViewFromWorld;

        public Matrix4x4 ClipFromView;

        /// <summary>
        /// The corner of the map with the least x and z, and the metres along its side, as the views step last set
        /// them for a draw.
        /// </summary>
        public Vector2 WorldMin;

        public float Extent;

        public float Top;

        /// <summary>
        /// What the views step made the map from this frame.
        /// </summary>
        public DrawnMap Map;

        /// <summary>
        /// The frame in which the draw step last had its maps, which a capture view of the frame shares; none before.
        /// </summary>
        public uint MappedFrame = uint.MaxValue;

        /// <summary>
        /// The camera's position when the views step last gave the view of a draw.
        /// </summary>
        public Vector3 DrawnCamera;

        /// <summary>
        /// Counts the times that the camera moved <see cref="SkyOcclusionSettings.RedrawDistance"/> from
        /// <see cref="DrawnCamera"/>.
        /// </summary>
        public uint Recentres;

        /// <summary>
        /// The world's count of the frames in which an instance moved, as of the last frame.
        /// </summary>
        public uint MovedVersion;

        /// <summary>
        /// Counts the frames in which an instance moved within the map.
        /// </summary>
        public uint MovesInMap;

        // The strips of horizons that the heights of a move left old, and where the next frame looks for one to bake.
        public uint OldStrips;

        public int NextStrip;
    }
}

/// <summary>
/// What the views step takes for each view: the view, and the world whose instances the map holds.
/// </summary>
public readonly record struct SkyOcclusionViewInputs(RenderView View, GpuWorld World);

/// <summary>
/// What the draw step takes for each view: the G-buffer of the view, which the renderer drew, with the transparency's
/// layers, the world, the view from above of the views step, and the draws that the culling kept for it.
/// </summary>
public readonly record struct SkyOcclusionInputs(
    GBuffer GBuffer,
    GpuWorld World,
    AuxiliaryViews Views,
    DrawLists Draws
);
