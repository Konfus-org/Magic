using System.Numerics;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.GpuCulling;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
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
/// culling, as the sun's cascades are, and drawn again when the camera moves <see cref="RedrawDistance"/> from where
/// it was drawn, when the world's instances are replaced or change in count, when an instance moves within the map,
/// or when the map was not drawn in the frame before. Between redraws the map keeps its heights, and the views step
/// gives the culling no view. The talk gives no numbers, so they are Magic's: the size of the map is a setting, the
/// redraw distance a constant here, and the offset along the normal and the fade constants of
/// <c>SkyOcclusion/Occlusion.slang</c>.
/// </remarks>
public sealed class Renderer : IRender<SkyOcclusionViewInputs, AuxiliaryViews>, IRenderFrom<SkyOcclusionInputs>
{
    /// <summary>
    /// The metres over the camera at which the view from above starts. What is higher is drawn at that height.
    /// </summary>
    private const float Above = 100;

    /// <summary>
    /// The metres from the top of the view to its bottom.
    /// </summary>
    private const float Depth = 400;

    /// <summary>
    /// The metres that the camera moves from where the map was last drawn before the map is drawn again.
    /// </summary>
    private const float RedrawDistance = 16;

    /// <summary>
    /// The stage of the passes that write the sky's visibility of the surfaces: after
    /// <see cref="DeferredStage.Lighting"/>, where the other gems write the image, and before the light pass. So the
    /// gem reads their writes, in any order of the gems.
    /// </summary>
    private static readonly RenderStage _visibilityStage = new(80);

    private readonly SkyOcclusionSettings _settings;

    private readonly GpuResources _gpu;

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

    internal Renderer(SkyOcclusionSettings settings, Assets assets, GpuResources gpu)
    {
        _settings = settings;
        _gpu = gpu;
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
        if (world.MovedVersion != state.MovedVersion)
        {
            state.MovedVersion = world.MovedVersion;
            Vector2 mapMax = state.WorldMin + new Vector2(state.Drawn.Extent);
            bool isInMap =
                world.MovedMax.X >= state.WorldMin.X
                && world.MovedMin.X <= mapMax.X
                && world.MovedMax.Z >= state.WorldMin.Y
                && world.MovedMin.Z <= mapMax.Y;
            if (isInMap)
                state.MovesInMap++;
        }

        DrawnMap map = new(_settings.Size, extent, world.InstanceCount, world.InstancesVersion, state.MovesInMap);
        state.IsRedrawn =
            state.Drawn != map
            || world.IsNew
            || !state.DrawnFrame.IsFrameBefore(input.View.FrameCount)
            || Vector3.Distance(camera, state.DrawnCamera) >= RedrawDistance;
        state.Camera = camera;
        if (!state.IsRedrawn)
            return default(AuxiliaryViews);

        Vector2 center = new(MathF.Floor(camera.X / texel) * texel, MathF.Floor(camera.Z / texel) * texel);
        float top = camera.Y + Above;

        // The view looks down: its x is the world's x, its y the world's z and its z down. Row vectors, so the rows of
        // the view's rotation are the world's axes in it.
        Matrix4x4 viewFromWorld = new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, -center.X, -center.Y, top, 1);

        // Orthographic and reversed, as the sun's cascades: 1 at the top, 0 at the bottom.
        Matrix4x4 clipFromView = new(2 / extent, 0, 0, 0, 0, 2 / extent, 0, 0, 0, 0, -1 / Depth, 0, 0, 0, 1, 1);
        Matrix4x4 clipFromWorld = viewFromWorld * clipFromView;
        state.ViewFromWorld = viewFromWorld;
        state.ClipFromView = clipFromView;
        state.ClipFromWorld[0] = clipFromWorld;

        // Without its top: what is higher than the top of the view is drawn at the top, as the depth is clamped.
        state.Frustums[0] = GpuFrustum.FromClipFromWorld(clipFromWorld).WithoutNear();
        state.TexelSizes[0] = texel;
        state.WorldMin = center - new Vector2(extent / 2);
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
        RenderFrame mapFrame = owner is { } ownerView ? frame.ForView(ownerView) : frame;
        bool isRedrawn = state.IsRedrawn && owner is null;
        if (
            !_gpu.IsReady(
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
            if (owner is null)
                state.Drawn = default;

            return;
        }

        if (owner is not null && state.Drawn == default)
            return;

        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        GpuWorld world = input.World;
        DrawLists draws = input.Draws;
        int size = _settings.Size;
        TextureDescription depthMap = new(
            "Sky occlusion depth",
            size,
            size,
            GpuFormat.D32Sfloat,
            TextureUsages.DepthTarget | TextureUsages.Sampled
        );
        TextureDescription heightMap = new("Sky occlusion heights", size, size, GpuFormat.R32Sfloat);
        TextureDescription horizonMap = new("Sky occlusion horizons first", size, size, GpuFormat.R16G16B16A16Sfloat);
        GpuTexture depth = _gpu.GetTransientTexture(frame, depthMap);
        GpuTexture across = _gpu.GetTransientTexture(frame, heightMap with { Name = "Sky occlusion heights across" });
        GpuTexture heights = _gpu.GetTexture(mapFrame, heightMap);
        GpuTexture solidDepth = _gpu.GetTransientTexture(frame, depthMap with { Name = "Sky occlusion solid depth" });
        GpuTexture solidHeights = _gpu.GetTexture(mapFrame, heightMap with { Name = "Sky occlusion solid heights" });
        GpuTexture rawSolidHeights = _gpu.GetTexture(
            mapFrame,
            heightMap with
            {
                Name = "Sky occlusion raw solid heights",
            }
        );
        GpuTexture horizonsFirst = _gpu.GetTexture(mapFrame, horizonMap);
        GpuTexture horizonsLast = _gpu.GetTexture(mapFrame, horizonMap with { Name = "Sky occlusion horizons last" });

        // A texel of the half-size map stands for 2 by 2 pixels of the view.
        int screenWidth = (view.Size.Width + 1) / 2;
        int screenHeight = (view.Size.Height + 1) / 2;
        GpuTexture screenVisibility = _gpu.GetTransientTexture(
            frame,
            new TextureDescription("Sky occlusion screen visibility", screenWidth, screenHeight, GpuFormat.R16G16Sfloat)
        );
        GpuBuffer viewRow = _gpu.GetBuffer(
            frame,
            new BufferDescription("Sky occlusion view", Marshal.SizeOf<GpuView>())
        );
        GpuBuffer drawConstants = _gpu.GetBuffer(
            frame,
            new BufferDescription("Sky occlusion draw constants", Marshal.SizeOf<DrawConstants>())
        );
        GpuBuffer blurConstants = _gpu.GetBuffer(
            frame,
            new BufferDescription("Sky occlusion blur constants", Marshal.SizeOf<BlurHeightsConstants>())
        );
        GpuBuffer solidBlurConstants = _gpu.GetBuffer(
            frame,
            new BufferDescription("Sky occlusion solid blur constants", Marshal.SizeOf<BlurHeightsConstants>())
        );
        SkyOcclusionConstants occlusion = new()
        {
            Heights = heights.Id,
            SolidHeights = solidHeights.Id,
            HeightFilter = _gpu.GetSampler(frame, Samplers.LinearClamp).Id,
            WorldMin = state.WorldMin,
            InverseExtent = 1 / _settings.Extent,
            RawSolidHeights = rawSolidHeights.Id,
            Size = (uint)size,
            HorizonsFirst = horizonsFirst.Id,
            HorizonsLast = horizonsLast.Id,
            ScreenVisibility = screenVisibility.Id,
        };
        GpuBuffer occlusionConstants = _gpu.GetConstants(frame, "Sky occlusion constants", occlusion);
        ScreenVisibilityConstants screen = new()
        {
            View = view.Row.Id,
            Depth = gbuffer.Depth.Id,
            Occlusion = occlusionConstants.Id,
            Target = screenVisibility.Id,
            Normal = gbuffer.Normal.Id,
            Layers = gbuffer.Layers.Id,
        };
        GpuBuffer screenConstants = _gpu.GetConstants(frame, "Sky visibility constants", screen);
        ReadOnlySpan<GpuResource> reads =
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
                DepthRange = Depth,
            };
            BlurHeightsConstants solidBlur = blur with
            {
                Depth = solidDepth.Id,
                Heights = solidHeights.Id,
                Raw = rawSolidHeights.Id,
            };
            _gpu.Upload(
                viewRow,
                [
                    GpuView.CreateStill(
                        state.ViewFromWorld,
                        state.ClipFromView,
                        state.ClipFromWorld[0],
                        _settings.Size,
                        view.Exposure,
                        view.FrameCount
                    ),
                ]
            );
            _gpu.Upload(drawConstants, [constants]);
            _gpu.Upload(blurConstants, [blur]);
            _gpu.Upload(solidBlurConstants, [solidBlur]);
        }

        if (frame.LacksResource)
        {
            if (owner is null)
                state.Drawn = default;

            return;
        }

        if (isRedrawn)
        {
            // The heights of everything, and of the solid surfaces alone: a porous surface fades from the solid
            // surfaces to everything, and the march reads the solid surfaces before the blur.
            DrawHeights(graph, input, depth, viewRow, drawConstants, false);
            Blur(graph, blurConstants, depth, across, heights, GpuTexture.None, size);
            DrawHeights(graph, input, solidDepth, viewRow, drawConstants, true);
            Blur(graph, solidBlurConstants, solidDepth, across, solidHeights, rawSolidHeights, size);
            // The horizons of each texel in the open, which a point in the open reads in place of a march of its own.
            graph
                .Compute(
                    "Sky occlusion horizons",
                    _bakeHorizons,
                    new GpuConstants(occlusionConstants.Id),
                    DeferredStage.Lighting
                )
                .Reads(occlusionConstants, rawSolidHeights)
                .Writes(horizonsFirst, horizonsLast)
                .DispatchOver(size, size);

            state.Drawn = new DrawnMap(
                size,
                _settings.Extent,
                world.InstanceCount,
                world.InstancesVersion,
                state.MovesInMap
            );
            state.DrawnCamera = state.Camera;
        }

        if (owner is null)
            state.DrawnFrame = new LastRun(view.FrameCount);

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
    /// The settings and the instances that a map was drawn with: a change to any of them, or an instance that moved
    /// within the map, draws it again.
    /// </summary>
    private readonly record struct DrawnMap(
        int Size,
        float Extent,
        int InstanceCount,
        uint InstancesVersion,
        uint MovesInMap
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

        public Vector2 WorldMin;

        public float Top;

        /// <summary>
        /// Whether the views step asked for the map to be drawn again this frame.
        /// </summary>
        public bool IsRedrawn;

        /// <summary>
        /// The camera's position this frame.
        /// </summary>
        public Vector3 Camera;

        /// <summary>
        /// What the map was last drawn with; the default before the first draw, and after a frame that did not draw it.
        /// </summary>
        public DrawnMap Drawn;

        public Vector3 DrawnCamera;

        /// <summary>
        /// The world's count of the frames in which an instance moved, as of the last frame.
        /// </summary>
        public uint MovedVersion;

        /// <summary>
        /// Counts the frames in which an instance moved within the map.
        /// </summary>
        public uint MovesInMap;

        /// <summary>
        /// The last frame that drew the map or kept it.
        /// </summary>
        public LastRun DrawnFrame;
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
