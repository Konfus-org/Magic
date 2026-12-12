using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics;
using Magic.Media;
using Magic.Utils;

namespace Magic.SkyOcclusion;

/// <summary>
/// What the first step takes for each view: the view.
/// </summary>
public readonly record struct SkyOcclusionViewInputs(RenderView View, GpuScene Scene);

/// <summary>
/// What the second step takes for each view: the view, the scene, the view from above of the first step, the draws that
/// the culling kept for it, and the surfaces that the prepass drew, with the transparency's layers.
/// </summary>
public readonly record struct SkyOcclusionInputs(
    GBuffer GBuffer,
    GpuScene Scene,
    AuxiliaryViews Views,
    DrawLists Draws,
    DrawnSurfaces Surfaces
);

/// <summary>
/// The World Ambient Occlusion of Assassin's Creed (Wronski, "Assassin's Creed 4: Black Flag: Lighting, Weather and
/// Atmospheric Effects", Ubisoft, 2014, slides 41 to 43; St-Amour, "Rendering Assassin's Creed III", GDC 2013): the
/// depth of the scene from above, blurred, gives the height of what covers each point, and the sky's light fades under
/// it. The gem writes the part of the sky that each surface sees into the image <see cref="SurfaceImages.EnvironmentVisibility"/>,
/// which the shading reads.
/// </summary>
/// <remarks>
/// The talk renders the depth from above offline, for a static world. Here it is drawn around the camera, through the
/// culling, as the sun's cascades are, and drawn again when the camera moves <see cref="RedrawDistance"/>
/// from where it was drawn, when the scene's instances are replaced or change in count, when an instance moves within the map, or when the map was not drawn
/// in the frame before. Between redraws the map keeps its heights, and the views step gives the culling no view. The
/// talk gives no numbers, so they are Magic's: the size of the map is a setting, the redraw distance a constant here,
/// and the offset along the normal and the fade constants of <c>SkyOcclusion/Occlusion.slang</c>.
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

    private readonly SkyOcclusionSettings _settings;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _vertex;

    private readonly ShaderEntry _depthPixel;

    private readonly ShaderEntry _maskedDepthPixel;

    private readonly ShaderEntry _blurX;

    private readonly ShaderEntry _blurY;

    private readonly ShaderEntry _bakeHorizons;

    private readonly ShaderEntry _screenVisibility;

    private readonly ShaderEntry _skyVisibility;

    private readonly Dictionary<(ShaderTypeArgument, bool), DrawShaders> _shaders = [];

    /// <summary>
    /// What each view holds of its view from above this frame, by its index.
    /// </summary>
    private readonly List<ViewState> _views = [];

    private readonly IndirectRange[] _ranges = new IndirectRange[1];

    internal Renderer(SkyOcclusionSettings settings, Assets assets, IGraphicsApi gpu)
    {
        _settings = settings;
        _gpu = gpu;
        _vertex = PassShaders.GetEntry(assets, "SkyOcclusion/DrawHeights", "DrawHeightVertex", ShaderStage.Vertex);
        _depthPixel = PassShaders.GetEntry(assets, "Shading/Depth", "DrawDepthPixel", ShaderStage.Pixel);
        _maskedDepthPixel = PassShaders.GetEntry(assets, "Shading/Depth", "DrawMaskedDepthPixel", ShaderStage.Pixel);
        _blurX = PassShaders.GetEntry(assets, "SkyOcclusion/BlurHeights", "cs_blur_heights_x");
        _blurY = PassShaders.GetEntry(assets, "SkyOcclusion/BlurHeights", "cs_blur_heights_y");
        _bakeHorizons = PassShaders.GetEntry(assets, "SkyOcclusion/BakeHorizons", "cs_bake_horizons");
        _screenVisibility = PassShaders.GetEntry(assets, "SkyOcclusion/ScreenVisibility", "cs_screen_visibility");
        _skyVisibility = PassShaders.GetEntry(assets, "SkyOcclusion/ScreenVisibility", "cs_sky_visibility");
    }

    /// <summary>
    /// The views step: the view from above, centred on the camera at whole texels so that the map does not swim as the
    /// camera moves. With no view when the map keeps what it drew.
    /// </summary>
    public AuxiliaryViews? Render(in RenderFrame frame, RenderGraph graph, in SkyOcclusionViewInputs input)
    {
        ViewState state = GetState(frame.View);
        float extent = _settings.Extent;
        float texel = extent / _settings.Size;
        Vector3 camera = input.View.Matrices.Position;
        GpuScene scene = input.Scene;
        // An instance that moved outside the map leaves its heights as they are.
        if (scene.MovedVersion != state.MovedVersion)
        {
            state.MovedVersion = scene.MovedVersion;
            Vector2 mapMax = state.WorldMin + new Vector2(state.Drawn.Extent);
            bool isInMap =
                scene.MovedMax.X >= state.WorldMin.X
                && scene.MovedMin.X <= mapMax.X
                && scene.MovedMax.Z >= state.WorldMin.Y
                && scene.MovedMin.Z <= mapMax.Y;
            if (isInMap)
                state.MovesInMap++;
        }

        DrawnMap map = new(_settings.Size, extent, scene.InstanceCount, scene.InstancesVersion, state.MovesInMap);
        state.IsRedrawn =
            state.Drawn != map
            || scene.IsWorldNew
            || input.View.FrameCount != state.DrawnFrame + 1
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
        state.Frustums[0] = FrustumPlanes.FromClipFromWorld(clipFromWorld).WithoutNear();
        state.TexelSizes[0] = texel;
        state.WorldMin = center - new Vector2(extent / 2);
        state.Top = top;

        return new AuxiliaryViews(state.ClipFromWorld, state.Frustums, state.TexelSizes);
    }

    /// <summary>
    /// The draw step: the depth from above, its heights blurred, and the constants that the shading reads.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in SkyOcclusionInputs input)
    {
        GpuState shaderState = _gpu.GetState(
            _vertex,
            _depthPixel,
            _blurX,
            _blurY,
            _bakeHorizons,
            _screenVisibility,
            _skyVisibility
        );
        if (shaderState == GpuState.Failed)
            frame.Fail(RenderFailure.Shader, "The sky's occlusion is not drawn", "a shader of the gem was not built.");

        ViewState state = GetState(frame.View);
        if (shaderState != GpuState.Ready)
        {
            state.Drawn = default;

            return;
        }

        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        GpuScene scene = input.Scene;
        DrawLists draws = input.Draws;
        int size = _settings.Size;
        Result<GpuTexture> depth = _gpu.GetTransientTexture(
            new TextureDescription(
                "Sky occlusion depth",
                size,
                size,
                GpuFormat.D32Sfloat,
                TextureUsages.DepthTarget | TextureUsages.Sampled
            ),
            view.Index
        );
        Result<GpuTexture> across = _gpu.GetTransientTexture(
            new TextureDescription("Sky occlusion heights across", size, size, GpuFormat.R32Sfloat),
            view.Index
        );
        Result<GpuTexture> heights = _gpu.GetTexture(
            new TextureDescription("Sky occlusion heights", size, size, GpuFormat.R32Sfloat),
            view.Index
        );
        Result<GpuTexture> solidDepth = _gpu.GetTransientTexture(
            new TextureDescription(
                "Sky occlusion solid depth",
                size,
                size,
                GpuFormat.D32Sfloat,
                TextureUsages.DepthTarget | TextureUsages.Sampled
            ),
            view.Index
        );
        Result<GpuTexture> solidHeights = _gpu.GetTexture(
            new TextureDescription("Sky occlusion solid heights", size, size, GpuFormat.R32Sfloat),
            view.Index
        );
        Result<GpuTexture> rawSolidHeights = _gpu.GetTexture(
            new TextureDescription("Sky occlusion raw solid heights", size, size, GpuFormat.R32Sfloat),
            view.Index
        );
        Result<GpuTexture> horizonsFirst = _gpu.GetTexture(
            new TextureDescription("Sky occlusion horizons first", size, size, GpuFormat.R16G16B16A16Sfloat),
            view.Index
        );
        Result<GpuTexture> horizonsLast = _gpu.GetTexture(
            new TextureDescription("Sky occlusion horizons last", size, size, GpuFormat.R16G16B16A16Sfloat),
            view.Index
        );
        // A texel of the half-size map stands for 2 by 2 pixels of the view.
        int screenWidth = (view.Size.Width + 1) / 2;
        int screenHeight = (view.Size.Height + 1) / 2;
        Result<GpuTexture> screenVisibility = _gpu.GetTransientTexture(
            new TextureDescription(
                "Sky occlusion screen visibility",
                screenWidth,
                screenHeight,
                GpuFormat.R16G16Sfloat
            ),
            view.Index
        );
        Result<GpuBuffer> screenConstants = _gpu.GetBuffer(
            new BufferDescription("Sky visibility constants", Marshal.SizeOf<ScreenVisibilityConstants>()),
            view.Index
        );
        Result<GpuBuffer> viewRow = _gpu.GetBuffer(
            new BufferDescription("Sky occlusion view", Marshal.SizeOf<GpuView>()),
            view.Index
        );
        Result<GpuBuffer> drawConstants = _gpu.GetBuffer(
            new BufferDescription("Sky occlusion draw constants", Marshal.SizeOf<DrawConstants>()),
            view.Index
        );
        Result<GpuBuffer> blurConstants = _gpu.GetBuffer(
            new BufferDescription("Sky occlusion blur constants", Marshal.SizeOf<BlurConstants>()),
            view.Index
        );
        Result<GpuBuffer> solidBlurConstants = _gpu.GetBuffer(
            new BufferDescription("Sky occlusion solid blur constants", Marshal.SizeOf<BlurConstants>()),
            view.Index
        );
        Result<GpuBuffer> occlusionConstants = _gpu.GetBuffer(
            new BufferDescription("Sky occlusion constants", Marshal.SizeOf<SkyOcclusionConstants>()),
            view.Index
        );
        Result<GpuSampler> linearClamp = _gpu.GetSampler(Samplers.LinearClamp);
        Result found = Result.FindFailure(
            depth,
            across,
            heights,
            solidDepth,
            solidHeights,
            rawSolidHeights,
            horizonsFirst,
            horizonsLast,
            screenVisibility,
            screenConstants,
            viewRow,
            drawConstants,
            blurConstants,
            solidBlurConstants,
            occlusionConstants,
            linearClamp
        );
        if (!found.Ok)
        {
            state.Drawn = default;
            frame.Fail(RenderFailure.Resource, "The sky's occlusion is not drawn", found.Error);

            return;
        }

        SkyOcclusionConstants occlusion = new()
        {
            Heights = heights.Value.Id,
            SolidHeights = solidHeights.Value.Id,
            HeightFilter = linearClamp.Value.Id,
            WorldMin = state.WorldMin,
            InverseExtent = 1 / _settings.Extent,
            RawSolidHeights = rawSolidHeights.Value.Id,
            Size = (uint)size,
            HorizonsFirst = horizonsFirst.Value.Id,
            HorizonsLast = horizonsLast.Value.Id,
            ScreenVisibility = screenVisibility.Value.Id,
        };
        ScreenVisibilityConstants screen = new()
        {
            View = view.Row.Id,
            Depth = view.Depth.Id,
            Occlusion = occlusionConstants.Value.Id,
            Target = screenVisibility.Value.Id,
            Width = (uint)view.Size.Width,
            Height = (uint)view.Size.Height,
            Normals = gbuffer.Normals.Id,
            Layers = input.Surfaces.LayersId,
        };
        ReadOnlySpan<GpuResource> reads =
        [
            occlusionConstants.Value,
            heights.Value,
            solidHeights.Value,
            rawSolidHeights.Value,
            horizonsFirst.Value,
            horizonsLast.Value,
            screenVisibility.Value,
        ];

        // The map keeps the heights it drew: only the constants that the shading reads are sent again.
        if (!state.IsRedrawn)
        {
            state.DrawnFrame = view.FrameCount;
            if (graph.Upload(occlusionConstants.Value, [occlusion]) && graph.Upload(screenConstants.Value, [screen]))
            {
                DrawSkyVisibility(graph, input, reads, screenConstants.Value, screenWidth, screenHeight);

                return;
            }

            state.Drawn = default;
            frame.FailUpload("The sky's occlusion is not drawn");

            return;
        }

        DrawConstants constants = new()
        {
            View = viewRow.Value.Id,
            Scene = scene.Constants.Id,
            FrameCount = view.FrameCount,
            InstanceSlots = draws.Slots.Id,
        };
        BlurConstants blur = new()
        {
            Depth = depth.Value.Id,
            Across = across.Value.Id,
            Heights = heights.Value.Id,
            Raw = 0,
            Size = (uint)size,
            Top = state.Top,
            DepthRange = Depth,
        };
        BlurConstants solidBlur = blur with
        {
            Depth = solidDepth.Value.Id,
            Heights = solidHeights.Value.Id,
            Raw = rawSolidHeights.Value.Id,
        };
        bool isSent =
            graph.Upload(
                viewRow.Value,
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
            )
            && graph.Upload(drawConstants.Value, [constants])
            && graph.Upload(blurConstants.Value, [blur])
            && graph.Upload(solidBlurConstants.Value, [solidBlur])
            && graph.Upload(occlusionConstants.Value, [occlusion])
            && graph.Upload(screenConstants.Value, [screen]);
        if (!isSent)
        {
            state.Drawn = default;
            frame.FailUpload("The sky's occlusion is not drawn");

            return;
        }

        // The heights of everything, and of the solid surfaces alone: a porous surface fades from the solid surfaces
        // to everything, and the march reads the solid surfaces before the blur.
        DrawHeights(graph, input, depth.Value, viewRow.Value, drawConstants.Value, false);
        Blur(graph, blurConstants.Value, depth.Value, across.Value, heights.Value, GpuTexture.None, size);
        DrawHeights(graph, input, solidDepth.Value, viewRow.Value, drawConstants.Value, true);
        Blur(
            graph,
            solidBlurConstants.Value,
            solidDepth.Value,
            across.Value,
            solidHeights.Value,
            rawSolidHeights.Value,
            size
        );
        // The horizons of each texel in the open, which the shading reads in place of a march for each pixel.
        graph
            .Compute(
                "Sky occlusion horizons",
                _bakeHorizons,
                new GpuConstants(occlusionConstants.Value.Id),
                RenderStage.Lighting
            )
            .Reads(occlusionConstants.Value, rawSolidHeights.Value)
            .Writes(horizonsFirst.Value, horizonsLast.Value)
            .DispatchOver(size, size);

        state.Drawn = new DrawnMap(
            size,
            _settings.Extent,
            scene.InstanceCount,
            scene.InstancesVersion,
            state.MovesInMap
        );
        state.DrawnCamera = state.Camera;
        state.DrawnFrame = view.FrameCount;
        DrawSkyVisibility(graph, input, reads, screenConstants.Value, screenWidth, screenHeight);
    }

    /// <summary>
    /// Makes the half-size map of the part of the sky that each solid surface of the view sees, from the depths of
    /// the prepass and the maps in <paramref name="reads"/>. Then writes the part of the sky that each surface of the
    /// view sees, the transparency's layers too, into the image that the shading reads.
    /// </summary>
    private void DrawSkyVisibility(
        RenderGraph graph,
        in SkyOcclusionInputs input,
        ReadOnlySpan<GpuResource> reads,
        GpuBuffer screenConstants,
        int width,
        int height
    )
    {
        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        // The half-size pass reads what the earlier writes of the image left, to skip the surfaces that they leave
        // none of the sky's light. The full pass multiplies into them.
        ImageRef earlier = graph.ReadEarlier(SurfaceImages.EnvironmentVisibility, view.Size);
        ImageRef image = graph.Write(SurfaceImages.EnvironmentVisibility, view.Size);
        if (earlier.IsNone || image.IsNone)
            return;

        graph
            .Compute(
                "Screen sky visibility",
                _screenVisibility,
                new GpuConstants(screenConstants.Id, earlier.Table.Id, earlier.Slot, earlier.Write),
                RenderStage.Lighting
            )
            .Reads(screenConstants, view.Row, view.Depth, gbuffer.Normals)
            .Reads(reads[..6])
            .Writes(reads[6])
            .Writes(earlier)
            .DispatchOver(width, height);

        graph
            .Compute(
                "Sky visibility of the surfaces",
                _skyVisibility,
                new GpuConstants(screenConstants.Id, image.Table.Id, image.Slot, image.Write),
                RenderStage.Lighting
            )
            .Reads(screenConstants, view.Row, view.Depth, gbuffer.Normals)
            .Reads(reads)
            .Reads(input.Surfaces.LayerReads)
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
            .Compute("Sky occlusion blur across", _blurX, new GpuConstants(blurConstants.Id), RenderStage.Lighting)
            .Reads(blurConstants, depth)
            .Writes(across, raw)
            .DispatchOver(size, size);
        graph
            .Compute("Sky occlusion blur down", _blurY, new GpuConstants(blurConstants.Id), RenderStage.Lighting)
            .Reads(blurConstants, across)
            .Writes(heights)
            .DispatchOver(size, size);
    }

    /// <summary>
    /// Draws the opaque and masked batches that the culling kept for the view from above into its depth, the first
    /// clearing it, or with <paramref name="isSolidOnly"/> those whose material is not porous. The talk renders the
    /// scene's depth whole, so both sides of each face draw.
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
        GpuScene scene = input.Scene;
        DrawLists draws = input.Draws;
        int list = draws.FirstAuxiliaryList;
        ReadOnlySpan<GpuResource> reads =
        [
            drawConstants,
            viewRow,
            scene.Constants,
            scene.Vertices,
            scene.Instances,
            scene.Meshes,
            scene.Materials,
            draws.Slots,
        ];
        // The header's y tells the vertex stage to drop the porous instances.
        GpuConstants header = new(drawConstants.Id, isSolidOnly ? 1u : 0u);
        ReadOnlySpan<SceneBatch> batches = scene.Batches.Span;
        bool isCleared = false;
        for (int i = 0; i < batches.Length; i++)
        {
            SceneBatch batch = batches[i];
            if (batch.Phase is not (BatchPhase.Opaque or BatchPhase.Masked))
                continue;

            TargetLoad load = isCleared ? TargetLoad.Keep : TargetLoad.Clear;
            isCleared = true;
            _ranges[0] = draws.GetRange(list, i, batch);
            graph
                .Draw(
                    batch.Phase == BatchPhase.Masked ? "Sky occlusion depth masked" : "Sky occlusion depth",
                    GetShaders(batch),
                    new GpuRenderTargets
                    {
                        Depth = new GpuTarget { Texture = depth, Load = load },
                    },
                    header,
                    RenderStage.LightViews
                )
                .Reads(reads)
                .DrawIndexedIndirectCount(draws.Indices, draws.Arguments, draws.Counts, _ranges);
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
                    RenderStage.LightViews
                )
                .DrawIndexed(draws.Indices, []);
        }
    }

    /// <summary>
    /// The shaders of a batch's draws: only a masked batch evaluates its material, to cut out its holes.
    /// </summary>
    private DrawShaders GetShaders(in SceneBatch batch)
    {
        bool isMasked = batch.Phase == BatchPhase.Masked;
        (ShaderTypeArgument, bool) key = (isMasked ? batch.Material : default, isMasked);
        if (_shaders.TryGetValue(key, out DrawShaders shaders))
            return shaders;

        ShaderEntry pixel = isMasked ? _maskedDepthPixel with { TypeArguments = [batch.Material] } : _depthPixel;
        shaders = new DrawShaders(_vertex, pixel)
        {
            Depth = DepthMode.TestAndWrite,
            Cull = CullMode.None,
            DepthClamp = true,
        };
        _shaders[key] = shaders;

        return shaders;
    }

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

        public readonly FrustumPlanes[] Frustums = new FrustumPlanes[1];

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
        /// The scene's count of the frames in which an instance moved, as of the last frame.
        /// </summary>
        public uint MovedVersion;

        /// <summary>
        /// Counts the frames in which an instance moved within the map.
        /// </summary>
        public uint MovesInMap;

        /// <summary>
        /// The frame count of the last frame that drew the map or kept it.
        /// </summary>
        public uint DrawnFrame;
    }
}

/// <summary>
/// The twin of <c>BlurConstants</c> in <c>SkyOcclusion/BlurHeights.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BlurConstants
{
    public uint Depth;
    public uint Across;
    public uint Heights;
    public uint Size;
    public float Top;
    public float DepthRange;
    public uint Raw;
    public uint Pad;
}

/// <summary>
/// The twin of <c>SkyOcclusionConstants</c> in <c>SkyOcclusion/Occlusion.slang</c>: what the shading
/// reads.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SkyOcclusionConstants
{
    public uint Heights;
    public uint HeightFilter;
    public Vector2 WorldMin;
    public float InverseExtent;
    public uint SolidHeights;
    public uint RawSolidHeights;
    public uint Size;
    public uint HorizonsFirst;
    public uint HorizonsLast;
    public uint ScreenVisibility;
}

/// <summary>
/// The twin of <c>ScreenVisibilityConstants</c> in <c>SkyOcclusion/ScreenVisibility.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ScreenVisibilityConstants
{
    public uint View;
    public uint Depth;
    public uint Occlusion;
    public uint Target;
    public uint Width;
    public uint Height;
    public uint Normals;
    public uint Layers;
}
