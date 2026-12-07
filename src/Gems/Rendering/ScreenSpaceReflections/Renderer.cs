using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.ForwardRendering;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.ScreenSpaceReflections;

/// <summary>
/// What the first step takes for each view: the view.
/// </summary>
public readonly record struct SsrViewInputs(ForwardView View);

/// <summary>
/// What the second step takes for each view: the view, its lit picture, the settings of the first step, and the sky's
/// light and the occlusions that dim it where a ray misses.
/// </summary>
public readonly record struct SsrInputs(
    ForwardView View,
    LitPicture Lit,
    ForwardRendering.ScreenSpaceReflections Reflections,
    SkyLight? SkyLight,
    SkyOcclusion? SkyOcclusion,
    AmbientOcclusion? Occlusion
);

/// <summary>
/// Bevy's screen-space reflections (crates/bevy_pbr/src/ssr, v0.20.1, MIT or Apache-2.0, THIRD-PARTY-NOTICES.md):
/// each pixel whose roughness they cover marches a ray drawn from its BRDF through the prepass depth, and takes the
/// lit picture where the ray hits, or the sky's specular light where it misses.
/// </summary>
/// <remarks>
/// The first step gives the settings to the forward shading, which leaves the sky's specular light of those pixels to
/// the reflections, as Bevy's <c>use_ssr</c>. The second copies the lit picture and adds the reflections to it in
/// <see cref="ForwardStages.Reflections"/>, after the opaque surfaces and the sky, before the surfaces that light goes
/// through, as Bevy's SSR node runs after its opaque pass. Render thread.
/// </remarks>
public sealed class Renderer : IRender<SsrViewInputs, ForwardRendering.ScreenSpaceReflections>, IRenderFrom<SsrInputs>
{
    /// <summary>
    /// The gem's debug view: the reflected light alone, which the pass writes in place of the lit picture.
    /// </summary>
    internal static readonly DebugView RawView = new(
        "ScreenSpaceReflections",
        "Raw",
        "The light that the screen-space reflections add, alone."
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

    private readonly ShaderEntry _ssr;

    /// <summary>
    /// What the forward shading reads for each view, by its index.
    /// </summary>
    private readonly List<GpuResource[]> _reads = [];

    internal Renderer(AssetManager assets, IGraphicsApi gpu)
    {
        _gpu = gpu;
        _ssr = PassShaders.GetEntry(assets, "ScreenSpaceReflections/Ssr", "cs_ssr");
    }

    /// <summary>
    /// The first step: the settings, which the forward shading reads.
    /// </summary>
    public ForwardRendering.ScreenSpaceReflections? Render(
        in RenderFrame frame,
        RenderGraph graph,
        in SsrViewInputs input
    )
    {
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription("SSR settings", Marshal.SizeOf<ScreenSpaceReflectionsUniform>()),
            input.View.Index
        );
        if (!constants.Ok || !graph.Upload(constants.Value, [_uniform]))
        {
            frame.Fail(
                RenderFailure.Resource,
                "No screen-space reflections",
                constants.Ok ? "no room to upload." : constants.Error
            );

            return null;
        }

        GpuResource[] reads = GetReads(input.View.Index);
        reads[0] = constants.Value;

        return new ForwardRendering.ScreenSpaceReflections(constants.Value, reads);
    }

    /// <summary>
    /// The second step: the reflections, added to the lit picture.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in SsrInputs input)
    {
        GpuState state = _gpu.GetState(_ssr);
        if (state == GpuState.Failed)
            frame.Fail(
                RenderFailure.Shader,
                "No screen-space reflections",
                "the shader of the reflections was not built."
            );

        if (state != GpuState.Ready)
            return;

        ForwardView view = input.View;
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
            View = view.View.Id,
            ColorTexture = source.Value.Id,
            ColorTarget = lit.Id,
            DepthPrepassTexture = view.Depth.Id,
            DepthLinearSampler = linear.Value.Id,
            DepthNearestSampler = nearest.Value.Id,
            Normals = view.Normals.Id,
            DeferredBase = view.DeferredBase.Id,
            DeferredProperties = view.DeferredProperties.Id,
            ColorSampler = linear.Value.Id,
            Environment = input.SkyLight?.Constants.Id ?? 0,
            SkyOcclusion = input.SkyOcclusion?.Constants.Id ?? 0,
            AmbientOcclusion = input.Occlusion?.Constants.Id ?? 0,
            FrameCount = view.FrameCount,
            IsRaw = frame.DebugView == RawView ? 1u : 0u,
        };
        if (!graph.Upload(constants.Value, [row]))
        {
            frame.FailUpload("No screen-space reflections");

            return;
        }

        // Bevy's post_process_write: the rays sample a copy of the picture, and the pass writes the picture.
        graph.Copy(lit, source.Value, ForwardStages.Reflections);
        graph
            .Compute("Screen-space reflections", _ssr, new GpuConstants(constants.Value.Id), ForwardStages.Reflections)
            .Reads(constants.Value, view.View, source.Value, view.Depth, view.Normals)
            .Reads(view.DeferredBase, view.DeferredProperties)
            .Reads(ReadsOf(input.SkyLight?.Reads))
            .Reads(ReadsOf(input.SkyOcclusion?.Reads))
            .Reads(view.PointEffects.Rows)
            .Reads(ReadsOf(input.Occlusion?.Reads))
            .Writes(lit)
            .DispatchOver(view.Size.Width, view.Size.Height);
    }

    private static ReadOnlySpan<GpuResource> ReadsOf(ReadOnlyMemory<GpuResource>? reads) =>
        reads is { } held ? held.Span : [];

    private GpuResource[] GetReads(int view)
    {
        while (_reads.Count <= view)
        {
            _reads.Add(new GpuResource[1]);
        }

        return _reads[view];
    }
}

/// <summary>
/// The twin of <c>ScreenSpaceReflectionsSettings</c> in <c>ForwardRendering/ScreenSpaceReflections.slang</c>: Bevy's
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
    public uint DeferredBase;
    public uint DeferredProperties;
    public uint ColorSampler;
    public uint Environment;
    public uint SkyOcclusion;
    public uint AmbientOcclusion;
    public uint FrameCount;

    /// <summary>
    /// 1 while the <c>ScreenSpaceReflections.Raw</c> debug view shows.
    /// </summary>
    public uint IsRaw;

    public uint Pad1;
}
