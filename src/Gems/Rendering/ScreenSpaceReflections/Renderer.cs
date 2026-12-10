using System.Runtime.InteropServices;
using Magic.Graphics;
using Magic.Media;
using Magic.Utils;

namespace Magic.ScreenSpaceReflections;

/// <summary>
/// What the first step takes for each view: its G-buffer and the surfaces that the renderer drew.
/// </summary>
public readonly record struct SsrRayInputs(GBuffer GBuffer, DrawnSurfaces Surfaces);

/// <summary>
/// The rays of a view, which the first step marches: the texture of where each pixel's ray hits.
/// </summary>
public readonly record struct SsrRays(GpuTexture Hits);

/// <summary>
/// What the second step takes for each view: its G-buffer, its lit picture and the rays of the first step.
/// </summary>
public readonly record struct SsrInputs(GBuffer GBuffer, LitPicture Lit, SsrRays Rays);

/// <summary>
/// Bevy's screen-space reflections (crates/bevy_pbr/src/ssr, v0.20.1, MIT or Apache-2.0, THIRD-PARTY-NOTICES.md):
/// each pixel whose roughness they cover marches a ray drawn from its BRDF through the prepass depth, and takes the
/// lit picture where the ray hits, or the sky's specular light where it misses.
/// </summary>
/// <remarks>
/// The first step marches the rays in <see cref="RenderStage.Lighting"/>, before the light pass. It keeps where each
/// ray hits, and scales the specular channel of Core's <see cref="SurfaceImages.EnvironmentVisibility"/> by what
/// the rays miss, so the light pass adds the sky's specular light only there. The second copies the lit picture and
/// adds the light at each hit in <see cref="RenderStage.Reflections"/>, after the opaque surfaces and the sky, before
/// the surfaces that light goes through, as Bevy's SSR node runs after its opaque pass. Render thread.
/// </remarks>
public sealed class Renderer : IRender<SsrRayInputs, SsrRays>, IRenderFrom<SsrInputs>
{
    /// <summary>
    /// The gem's debug view: the reflected light of the hits alone, which the pass writes in place of the lit picture.
    /// </summary>
    internal static readonly DebugView RawView = new(
        "ScreenSpaceReflections",
        "Raw",
        "The light that the screen-space reflections add at their hits, alone."
    );

    /// <summary>
    /// Bevy's <c>ScreenSpaceReflections</c> defaults: the reflections appear from a perceptual roughness of 0.08, are
    /// whole from 0.12, fade from 0.55 and end at 0.6. The march takes each fragment of the depth as 0.25 m thick,
    /// takes 10 even linear steps to a first hit, then 5 steps of bisection and the secant method.
    /// </summary>
    private static readonly ScreenSpaceReflectionsUniform _uniform = new()
    {
        MinPerceptualRoughness = 0.08f,
        MinPerceptualRoughnessFullyActive = 0.12f,
        MaxPerceptualRoughnessStartsToFade = 0.55f,
        MaxPerceptualRoughness = 0.6f,
        Thickness = 0.25f,
        LinearSteps = 10,
        LinearMarchExponent = 1,
        BisectionSteps = 5,
    };

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _rays;

    private readonly ShaderEntry _ssr;

    internal Renderer(Assets assets, IGraphicsApi gpu)
    {
        _gpu = gpu;
        _rays = PassShaders.GetEntry(assets, "ScreenSpaceReflections/Ssr", "cs_ssr_rays");
        _ssr = PassShaders.GetEntry(assets, "ScreenSpaceReflections/Ssr", "cs_ssr");
    }

    /// <summary>
    /// The first step: marches the rays, and scales the sky's specular visibility by what they miss.
    /// </summary>
    /// <returns>The rays, or none while the shaders build or when what the step writes is not made.</returns>
    public SsrRays? Render(in RenderFrame frame, RenderGraph graph, in SsrRayInputs input)
    {
        GpuState state = _gpu.GetState(_rays, _ssr);
        if (state == GpuState.Failed)
            frame.Fail(
                RenderFailure.Shader,
                "No screen-space reflections",
                "the shader of the reflections was not built."
            );

        if (state != GpuState.Ready)
            return null;

        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        Result<GpuTexture> hits = _gpu.GetTransientTexture(
            new TextureDescription("SSR hits", view.Size.Width, view.Size.Height, GpuFormat.R16G16Unorm),
            view.Index
        );
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription("SSR ray constants", Marshal.SizeOf<SsrConstants>()),
            view.Index
        );
        Result<GpuSampler> linear = _gpu.GetSampler(Samplers.LinearClamp);
        Result<GpuSampler> nearest = _gpu.GetSampler(Samplers.NearestClamp);
        Result found = Result.FindFailure(hits, constants, linear, nearest);
        if (!found.Ok)
        {
            frame.Fail(RenderFailure.Resource, "No screen-space reflections", found.Error);

            return null;
        }

        ImageRef skyVisibility = graph.Write(SurfaceImages.EnvironmentVisibility, view.Size);
        SsrConstants row = new()
        {
            Settings = _uniform,
            View = view.Row.Id,
            DepthPrepassTexture = view.Depth.Id,
            DepthLinearSampler = linear.Value.Id,
            DepthNearestSampler = nearest.Value.Id,
            Normals = gbuffer.Normals.Id,
            SurfaceBase = gbuffer.SurfaceBase.Id,
            SurfaceProperties = gbuffer.SurfaceProperties.Id,
            Hits = hits.Value.Id,
            EnvironmentVisibility = skyVisibility,
            Layers = input.Surfaces.LayersId,
            FrameCount = view.FrameCount,
        };
        if (!graph.Upload(constants.Value, [row]))
        {
            frame.FailUpload("No screen-space reflections");

            return null;
        }

        graph
            .Compute("Screen-space reflection rays", _rays, new GpuConstants(constants.Value.Id), RenderStage.Lighting)
            .Reads(constants.Value, view.Row, view.Depth, gbuffer.Normals, gbuffer.SurfaceBase)
            .Reads(gbuffer.SurfaceProperties)
            .Reads(input.Surfaces.LayerReads)
            .Writes(hits.Value)
            .Writes(skyVisibility)
            .DispatchOver(view.Size.Width, view.Size.Height);

        return new SsrRays(hits.Value);
    }

    /// <summary>
    /// The second step: the light at the hits, added to the lit picture.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in SsrInputs input)
    {
        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        GpuTexture lit = input.Lit.Color;
        Result<GpuTexture> source = _gpu.GetTransientTexture(
            new TextureDescription(
                "SSR color",
                view.Size.Width,
                view.Size.Height,
                GpuFormat.R16G16B16A16Sfloat,
                TextureUsages.Sampled | TextureUsages.CopyDestination
            ),
            view.Index
        );
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription("SSR constants", Marshal.SizeOf<SsrConstants>()),
            view.Index
        );
        Result<GpuSampler> linear = _gpu.GetSampler(Samplers.LinearClamp);
        Result<GpuSampler> nearest = _gpu.GetSampler(Samplers.NearestClamp);
        Result found = Result.FindFailure(source, constants, linear, nearest);
        if (!found.Ok)
        {
            frame.Fail(RenderFailure.Resource, "No screen-space reflections", found.Error);

            return;
        }

        SsrConstants row = new()
        {
            Settings = _uniform,
            View = view.Row.Id,
            ColorTexture = source.Value.Id,
            ColorTarget = lit.Id,
            DepthPrepassTexture = view.Depth.Id,
            DepthLinearSampler = linear.Value.Id,
            DepthNearestSampler = nearest.Value.Id,
            Normals = gbuffer.Normals.Id,
            SurfaceBase = gbuffer.SurfaceBase.Id,
            SurfaceProperties = gbuffer.SurfaceProperties.Id,
            ColorSampler = linear.Value.Id,
            Hits = input.Rays.Hits.Id,
            FrameCount = view.FrameCount,
            IsRaw = frame.DebugView == RawView ? 1u : 0u,
        };
        if (!graph.Upload(constants.Value, [row]))
        {
            frame.FailUpload("No screen-space reflections");

            return;
        }

        // Bevy's post_process_write: the rays sample a copy of the picture, and the pass writes the picture.
        graph.Copy(lit, source.Value, RenderStage.Reflections);
        graph
            .Compute("Screen-space reflections", _ssr, new GpuConstants(constants.Value.Id), RenderStage.Reflections)
            .Reads(constants.Value, view.Row, source.Value, view.Depth, gbuffer.Normals)
            .Reads(gbuffer.SurfaceBase, gbuffer.SurfaceProperties)
            .Reads(input.Rays.Hits)
            .Writes(lit)
            .DispatchOver(view.Size.Width, view.Size.Height);
    }
}

/// <summary>
/// The twin of <c>ScreenSpaceReflectionsSettings</c> in <c>ScreenSpaceReflections/Ssr.slang</c>: Bevy's
/// <c>ScreenSpaceReflectionsUniform</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ScreenSpaceReflectionsUniform
{
    public float MinPerceptualRoughness;
    public float MinPerceptualRoughnessFullyActive;
    public float MaxPerceptualRoughnessStartsToFade;
    public float MaxPerceptualRoughness;
    public float Thickness;
    public uint LinearSteps;
    public float LinearMarchExponent;
    public uint BisectionSteps;
}

/// <summary>
/// The twin of <c>SsrConstants</c> in <c>ScreenSpaceReflections/Ssr.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SsrConstants
{
    public ScreenSpaceReflectionsUniform Settings;
    public uint View;
    public uint ColorTexture;
    public uint ColorTarget;
    public uint DepthPrepassTexture;
    public uint DepthLinearSampler;
    public uint DepthNearestSampler;
    public uint Normals;
    public uint SurfaceBase;
    public uint SurfaceProperties;
    public uint ColorSampler;
    public uint Hits;
    public ImageRef EnvironmentVisibility;
    public uint Layers;
    public uint FrameCount;

    /// <summary>
    /// 1 while the <c>ScreenSpaceReflections.Raw</c> debug view shows.
    /// </summary>
    public uint IsRaw;

    public uint Pad1;
}
