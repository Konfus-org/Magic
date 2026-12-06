using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.ForwardRendering;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.SkyOcclusion;

/// <summary>
/// What the first step takes for each view: the view.
/// </summary>
public readonly record struct SkyOcclusionViewInputs(ForwardView View, GpuScene Scene);

/// <summary>
/// What the second step takes for each view: the view, the scene, the view from above of the first step, the draws that
/// the culling kept for it, and the views of the other gems, whose counts place its list among the draws.
/// </summary>
public readonly record struct SkyOcclusionInputs(
    ForwardView View,
    GpuScene Scene,
    SkyOcclusionViews Views,
    DrawLists Draws,
    ShadowViews? Shadows
);

/// <summary>
/// The World Ambient Occlusion of Assassin's Creed (Wronski, "Assassin's Creed 4: Black Flag: Lighting, Weather and
/// Atmospheric Effects", Ubisoft, 2014, slides 41 to 43; St-Amour, "Rendering Assassin's Creed III", GDC 2013): the
/// depth of the scene from above, blurred, gives the height of what covers each point, and the sky's light fades under
/// it. The forward shading reads it through <c>ForwardRendering/SkyOcclusion.slang</c>.
/// </summary>
/// <remarks>
/// The talk renders the depth from above offline, for a static world. Here it is drawn around the camera, through the
/// culling, as the sun's cascades are, and drawn again when the camera moves <see cref="SkyOcclusionSettings.RedrawDistance"/>
/// from where it was drawn, when the scene's instances are replaced or change in count, when an instance moves within the map, or when the map was not drawn
/// in the frame before. Between redraws the map keeps its heights, and the views step gives the culling no view. The
/// talk gives no numbers: the size of the map, the offset along the normal, the fade and the redraw distance are
/// Magic's settings.
/// </remarks>
public sealed class Renderer
    : IRender<SkyOcclusionViewInputs, SkyOcclusionViews>,
        IRender<SkyOcclusionInputs, ForwardRendering.SkyOcclusion>
{
    private readonly SkyOcclusionSettings _settings;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _vertex;

    private readonly ShaderEntry _depthPixel;

    private readonly ShaderEntry _maskedDepthPixel;

    private readonly ShaderEntry _blurX;

    private readonly ShaderEntry _blurY;

    private readonly ShaderEntry _bakeHorizons;

    private readonly ShaderEntry _screenVisibility;

    private readonly Dictionary<(ShaderTypeArgument, bool), DrawShaders> _shaders = [];

    /// <summary>
    /// What each view holds of its view from above this frame, by its index.
    /// </summary>
    private readonly List<ViewState> _views = [];

    private readonly IndirectRange[] _ranges = new IndirectRange[1];

    internal Renderer(SkyOcclusionSettings settings, AssetManager assets, IGraphicsApi gpu)
    {
        _settings = settings;
        _gpu = gpu;
        _vertex = PassShaders.GetEntry(assets, "SkyOcclusion/DrawHeights", "DrawHeightVertex", ShaderStage.Vertex);
        _depthPixel = PassShaders.GetEntry(assets, "ForwardRendering/Prepass", "DrawDepthPixel", ShaderStage.Pixel);
        _maskedDepthPixel = PassShaders.GetEntry(
            assets,
            "ForwardRendering/Prepass",
            "DrawMaskedDepthPixel",
            ShaderStage.Pixel
        );
        _blurX = PassShaders.GetEntry(assets, "SkyOcclusion/BlurHeights", "cs_blur_heights_x");
        _blurY = PassShaders.GetEntry(assets, "SkyOcclusion/BlurHeights", "cs_blur_heights_y");
        _bakeHorizons = PassShaders.GetEntry(assets, "SkyOcclusion/BakeHorizons", "cs_bake_horizons");
        _screenVisibility = PassShaders.GetEntry(assets, "SkyOcclusion/ScreenVisibility", "cs_screen_visibility");
    }

    /// <summary>
    /// The views step: the view from above, centred on the camera at whole texels so that the map does not swim as the
    /// camera moves. With no view when the map keeps what it drew.
    /// </summary>
    public SkyOcclusionViews? Render(in RenderFrame frame, RenderGraph graph, in SkyOcclusionViewInputs input)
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

        DrawnMap map = new(
            _settings.Size,
            extent,
            _settings.Above,
            _settings.Depth,
            scene.InstanceCount,
            scene.InstancesVersion,
            state.MovesInMap,
            _settings.IsHorizonOn,
            _settings.HorizonReach,
            _settings.HorizonSteps
        );
        state.IsRedrawn =
            state.Drawn != map
            || scene.IsWorldNew
            || input.View.FrameCount != state.DrawnFrame + 1
            || Vector3.Distance(camera, state.DrawnCamera) >= _settings.RedrawDistance;
        state.Camera = camera;
        if (!state.IsRedrawn)
            return new SkyOcclusionViews(
                ReadOnlyMemory<Matrix4x4>.Empty,
                ReadOnlyMemory<FrustumPlanes>.Empty,
                ReadOnlyMemory<float>.Empty
            );

        Vector2 center = new(MathF.Floor(camera.X / texel) * texel, MathF.Floor(camera.Z / texel) * texel);
        float top = camera.Y + _settings.Above;

        // The view looks down: its x is the world's x, its y the world's z and its z down. Row vectors, so the rows of
        // the view's rotation are the world's axes in it.
        Matrix4x4 viewFromWorld = new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, -center.X, -center.Y, top, 1);

        // Orthographic and reversed, as the sun's cascades: 1 at the top, 0 at the bottom.
        Matrix4x4 clipFromView = new(
            2 / extent,
            0,
            0,
            0,
            0,
            2 / extent,
            0,
            0,
            0,
            0,
            -1 / _settings.Depth,
            0,
            0,
            0,
            1,
            1
        );
        Matrix4x4 clipFromWorld = viewFromWorld * clipFromView;
        state.ViewFromWorld = viewFromWorld;
        state.ClipFromView = clipFromView;
        state.ClipFromWorld[0] = clipFromWorld;

        // Without its top: what is higher than the top of the view is drawn at the top, as the depth is clamped.
        state.Frustums[0] = FrustumPlanes.FromClipFromWorld(clipFromWorld).WithoutNear();
        state.TexelSizes[0] = texel;
        state.WorldMin = center - new Vector2(extent / 2);
        state.Top = top;

        return new SkyOcclusionViews(state.ClipFromWorld, state.Frustums, state.TexelSizes);
    }

    /// <summary>
    /// The draw step: the depth from above, its heights blurred, and the constants that the shading reads.
    /// </summary>
    public ForwardRendering.SkyOcclusion? Render(in RenderFrame frame, RenderGraph graph, in SkyOcclusionInputs input)
    {
        GpuState shaderState = _gpu.GetState(_vertex, _depthPixel, _blurX, _blurY, _bakeHorizons, _screenVisibility);
        if (shaderState == GpuState.Failed)
            frame.Fail(RenderFailure.Shader, "The sky's occlusion is not drawn", "a shader of the gem was not built.");

        ViewState state = GetState(frame.View);
        if (shaderState != GpuState.Ready)
        {
            state.Drawn = default;

            return null;
        }

        ForwardView view = input.View;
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
        Result<GpuTexture> rawHeights = _gpu.GetTexture(
            new TextureDescription("Sky occlusion raw heights", size, size, GpuFormat.R32Sfloat),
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
            new TextureDescription("Sky visibility", screenWidth, screenHeight, GpuFormat.R16G16Sfloat),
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
            new BufferDescription("Sky occlusion draw constants", Marshal.SizeOf<ForwardConstants>()),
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
        Result<GpuSampler> linearClamp = _gpu.GetSampler(
            new SamplerDescription
            {
                Filter = TextureFilter.Linear,
                MipFilter = TextureFilter.Nearest,
                Wrap = TextureWrap.Clamp,
            }
        );
        Result found = Result.FindFailure(
            depth,
            across,
            heights,
            solidDepth,
            solidHeights,
            rawHeights,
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

            return null;
        }

        SkyOcclusionConstants occlusion = new()
        {
            Heights = heights.Value.Id,
            SolidHeights = solidHeights.Value.Id,
            HeightFilter = linearClamp.Value.Id,
            WorldMin = state.WorldMin,
            InverseExtent = 1 / _settings.Extent,
            NormalOffset = _settings.NormalOffset,
            Falloff = _settings.Falloff,
            RawHeights = rawHeights.Value.Id,
            Size = (uint)size,
            UnderBias = _settings.UnderBias,
            IsHorizonOn = _settings.IsHorizonOn ? 1u : 0u,
            // A march of no length divides by 0, so its reach is one texel or more.
            HorizonReach = Math.Max(_settings.HorizonReach, _settings.Extent / size),
            HorizonSteps = (uint)Math.Max(_settings.HorizonSteps, 1),
            HorizonsFirst = horizonsFirst.Value.Id,
            HorizonsLast = horizonsLast.Value.Id,
            ScreenVisibility = _settings.IsHorizonOn ? screenVisibility.Value.Id : 0,
        };
        ScreenVisibilityConstants screen = new()
        {
            View = view.View.Id,
            Depth = view.Depth.Id,
            Properties = view.DeferredProperties.Id,
            Occlusion = occlusionConstants.Value.Id,
            Target = screenVisibility.Value.Id,
            Width = (uint)view.Size.Width,
            Height = (uint)view.Size.Height,
        };
        state.Reads[0] = occlusionConstants.Value;
        state.Reads[1] = heights.Value;
        state.Reads[2] = solidHeights.Value;
        state.Reads[3] = rawHeights.Value;
        state.Reads[4] = horizonsFirst.Value;
        state.Reads[5] = horizonsLast.Value;
        state.Reads[6] = screenVisibility.Value;
        ForwardRendering.SkyOcclusion kept = new(occlusionConstants.Value, state.Reads);

        // The map keeps the heights it drew: only the constants that the shading reads are sent again.
        if (!state.IsRedrawn)
        {
            state.DrawnFrame = view.FrameCount;
            if (graph.Upload(occlusionConstants.Value, [occlusion]) && graph.Upload(screenConstants.Value, [screen]))
            {
                DrawScreenVisibility(graph, view, state, screenConstants.Value, screenWidth, screenHeight);

                return kept;
            }

            state.Drawn = default;
            frame.Fail(RenderFailure.Resource, "The sky's occlusion is not drawn", "the upload ring has no room.");

            return null;
        }

        ForwardConstants constants = new()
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
            Raw = rawHeights.Value.Id,
            Size = (uint)size,
            Top = state.Top,
            DepthRange = _settings.Depth,
        };
        BlurConstants solidBlur = blur with { Depth = solidDepth.Value.Id, Heights = solidHeights.Value.Id, Raw = 0 };
        bool isSent =
            graph.Upload(viewRow.Value, [CreateViewRow(state, view)])
            && graph.Upload(drawConstants.Value, [constants])
            && graph.Upload(blurConstants.Value, [blur])
            && graph.Upload(solidBlurConstants.Value, [solidBlur])
            && graph.Upload(occlusionConstants.Value, [occlusion])
            && graph.Upload(screenConstants.Value, [screen]);
        if (!isSent)
        {
            state.Drawn = default;
            frame.Fail(RenderFailure.Resource, "The sky's occlusion is not drawn", "the upload ring has no room.");

            return null;
        }

        // The heights of everything, and of the solid surfaces alone, which a porous surface fades from.
        DrawHeights(graph, input, depth.Value, viewRow.Value, drawConstants.Value, false);
        Blur(graph, blurConstants.Value, depth.Value, across.Value, heights.Value, rawHeights.Value, size);
        DrawHeights(graph, input, solidDepth.Value, viewRow.Value, drawConstants.Value, true);
        Blur(
            graph,
            solidBlurConstants.Value,
            solidDepth.Value,
            across.Value,
            solidHeights.Value,
            GpuTexture.None,
            size
        );
        // The horizons of each texel in the open, which the shading reads in place of a march for each pixel.
        if (_settings.IsHorizonOn)
        {
            graph
                .Compute(
                    "Sky occlusion horizons",
                    _bakeHorizons,
                    new GpuConstants(occlusionConstants.Value.Id),
                    ForwardStages.Lighting
                )
                .Reads(occlusionConstants.Value, rawHeights.Value)
                .Writes(horizonsFirst.Value, horizonsLast.Value)
                .DispatchOver(size, size);
        }

        state.Drawn = new DrawnMap(
            size,
            _settings.Extent,
            _settings.Above,
            _settings.Depth,
            scene.InstanceCount,
            scene.InstancesVersion,
            state.MovesInMap,
            _settings.IsHorizonOn,
            _settings.HorizonReach,
            _settings.HorizonSteps
        );
        state.DrawnCamera = state.Camera;
        state.DrawnFrame = view.FrameCount;
        DrawScreenVisibility(graph, view, state, screenConstants.Value, screenWidth, screenHeight);

        return kept;
    }

    /// <summary>
    /// The row of the view from above, as the draws of its depth read it. It has no motion and no jitter.
    /// </summary>
    private static GpuView CreateViewRow(ViewState state, in ForwardView view)
    {
        Matrix4x4 clipFromWorld = state.ClipFromWorld[0];
        Matrix4x4.Invert(clipFromWorld, out Matrix4x4 worldFromClip);
        Matrix4x4.Invert(state.ViewFromWorld, out Matrix4x4 worldFromView);
        Matrix4x4.Invert(state.ClipFromView, out Matrix4x4 viewFromClip);

        return new GpuView
        {
            ClipFromWorld = clipFromWorld,
            UnjitteredClipFromWorld = clipFromWorld,
            WorldFromClip = worldFromClip,
            WorldFromView = worldFromView,
            ViewFromWorld = state.ViewFromWorld,
            ClipFromView = state.ClipFromView,
            ViewFromClip = viewFromClip,
            PreviousViewFromWorld = state.ViewFromWorld,
            PreviousClipFromWorld = clipFromWorld,
            PreviousUnjitteredClipFromWorld = clipFromWorld,
            PreviousClipFromView = state.ClipFromView,
            WorldPosition = worldFromView.Translation,
            Exposure = view.Exposure,
            Viewport = new Vector4(0, 0, state.Size, state.Size),
            FrameCount = view.FrameCount,
        };
    }

    /// <summary>
    /// Makes the half-size map of the part of the sky that each solid surface of the view sees, from the depths of
    /// the prepass and the maps in <paramref name="state"/>. The forward shading reads it in place of a march for
    /// each pixel. Without the horizons, the shading does not read it, so the pass does not run.
    /// </summary>
    private void DrawScreenVisibility(
        RenderGraph graph,
        in ForwardView view,
        ViewState state,
        GpuBuffer screenConstants,
        int width,
        int height
    )
    {
        if (!_settings.IsHorizonOn)
            return;

        ReadOnlySpan<GpuResource> reads = state.Reads;
        graph
            .Compute("Sky visibility", _screenVisibility, new GpuConstants(screenConstants.Id), ForwardStages.Lighting)
            .Reads(screenConstants, view.View, view.Depth, view.DeferredProperties)
            .Reads(reads[..6])
            .Writes(reads[6])
            .DispatchOver(width, height);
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
            .Compute("Sky occlusion blur across", _blurX, new GpuConstants(blurConstants.Id), ForwardStages.Lighting)
            .Reads(blurConstants, depth)
            .Writes(across, raw)
            .DispatchOver(size, size);
        graph
            .Compute("Sky occlusion blur down", _blurY, new GpuConstants(blurConstants.Id), ForwardStages.Lighting)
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
        int list = DrawLists.FirstShadowList + (input.Shadows?.ClipFromWorld.Length ?? 0);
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
                    ForwardStages.Shadows
                )
                .Reads(reads)
                .Indirect(draws.Arguments, draws.Counts)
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
                    ForwardStages.Shadows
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
            _views.Add(new ViewState { Size = _settings.Size });
        }

        ViewState state = _views[view];
        state.Size = _settings.Size;

        return state;
    }

    /// <summary>
    /// The settings and the instances that a map was drawn with: a change to any of them, or an instance that moved
    /// within the map, draws it again.
    /// </summary>
    private readonly record struct DrawnMap(
        int Size,
        float Extent,
        float Above,
        float Depth,
        int InstanceCount,
        uint InstancesVersion,
        uint MovesInMap,
        bool IsHorizonOn,
        float HorizonReach,
        int HorizonSteps
    );

    /// <summary>
    /// What a view holds of its view from above, kept across frames so that a frame allocates nothing.
    /// </summary>
    private sealed class ViewState
    {
        public readonly Matrix4x4[] ClipFromWorld = new Matrix4x4[1];

        public readonly FrustumPlanes[] Frustums = new FrustumPlanes[1];

        public readonly float[] TexelSizes = new float[1];

        public readonly GpuResource[] Reads = new GpuResource[7];

        public Matrix4x4 ViewFromWorld;

        public Matrix4x4 ClipFromView;

        public Vector2 WorldMin;

        public float Top;

        public int Size;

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
/// The twin of <c>SkyOcclusionConstants</c> in <c>ForwardRendering/SkyOcclusion.slang</c>: what the forward shading
/// reads.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SkyOcclusionConstants
{
    public uint Heights;
    public uint HeightFilter;
    public Vector2 WorldMin;
    public float InverseExtent;
    public float NormalOffset;
    public float Falloff;
    public uint SolidHeights;
    public uint RawHeights;
    public uint Size;
    public float UnderBias;
    public uint IsHorizonOn;
    public float HorizonReach;
    public uint HorizonSteps;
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
    public uint Properties;
    public uint Occlusion;
    public uint Target;
    public uint Width;
    public uint Height;
}
