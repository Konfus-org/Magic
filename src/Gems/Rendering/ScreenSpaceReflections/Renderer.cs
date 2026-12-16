using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Resources;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Projects;
using Magic.Utils;

namespace Magic.ScreenSpaceReflections;

/// <summary>
/// The gem: Bevy's screen-space reflections (crates/bevy_pbr/src/ssr, v0.20.1, MIT or Apache-2.0,
/// THIRD-PARTY-NOTICES.md): each pixel whose roughness they cover marches a ray drawn from its BRDF through the prepass
/// depth, and takes the lit picture where the ray hits, or the sky's specular light where it misses.
/// </summary>
/// <remarks>
/// The first step marches the rays in <see cref="DeferredStage.Lighting"/>, before the light pass. It keeps where each
/// ray hits, and scales the specular channel of the renderer's <see cref="SurfaceImages.EnvironmentVisibility"/> by
/// what the rays miss, so the light pass adds the sky's specular light only there. The second copies the lit picture
/// and adds the light at each hit in <see cref="DeferredStage.Reflections"/>, after the opaque surfaces and the sky,
/// before the surfaces that light goes through, as Bevy's SSR node runs after its opaque pass. Render thread.
/// </remarks>
public sealed class Renderer : Disposable, IGem, IRender<SsrRayInputs, SsrRays>, IRenderFrom<SsrInputs>
{
    /// <summary>
    /// The gem's debug view: the reflected light of the hits alone, which the pass writes in place of the lit picture.
    /// </summary>
    private static readonly DebugView _rawView = new(
        "ScreenSpaceReflections",
        "Raw",
        "The light that the screen-space reflections add at their hits, alone."
    );

    /// <summary>
    /// Bevy's <c>ScreenSpaceReflections</c> defaults: the reflections appear from a perceptual roughness of 0.08, are
    /// whole from 0.12, fade from 0.55 and end at 0.6. The march takes each fragment of the depth as 0.25 m thick,
    /// takes 10 even linear steps to a first hit, then 5 steps of bisection and the secant method.
    /// </summary>
    private static readonly ScreenSpaceReflectionsSettings _settings = new()
    {
        MinPerceptualRoughness = 0.08f,
        MinPerceptualRoughnessFullyActive = 0.12f,
        MaxPerceptualRoughnessStartsToFade = 0.55f,
        MaxPerceptualRoughness = 0.6f,
        Thickness = 0.25f,
        LinearSteps = 10,
        BisectionSteps = 5,
    };

    /// <summary>
    /// <see cref="_settings"/> while a reflection light lights the smooth surfaces: the reflections fade from 0.25 and
    /// end at 0.3. One ray a pixel on a rougher surface hits or misses at random, and the grain shows against the
    /// reflection light, which lights the rougher surfaces with no grain.
    /// </summary>
    private static readonly ScreenSpaceReflectionsSettings _settingsWithReflections = _settings with
    {
        MaxPerceptualRoughnessStartsToFade = 0.25f,
        MaxPerceptualRoughness = 0.3f,
    };

    private readonly GpuResources _gpu;

    private readonly ShaderEntry _rays;

    private readonly ShaderEntry _ssr;

    /// <summary>
    /// Makes the gem, and registers its debug view, <c>ScreenSpaceReflections.Raw</c>: the reflected light alone,
    /// which its pass writes in place of the lit picture.
    /// </summary>
    public Renderer(Assets assets, GpuResources gpu, DebugViews debugViews)
    {
        _gpu = gpu;
        Track(debugViews.Register(_rawView));
        _rays = ShaderEntry.Create(assets, "ScreenSpaceReflections/Ssr", "MarchReflectionRays");
        _ssr = ShaderEntry.Create(assets, "ScreenSpaceReflections/Ssr", "AddReflections");
    }

    /// <summary>
    /// The first step: marches the rays, and scales the sky's specular visibility by what they miss.
    /// </summary>
    /// <returns>The rays, or none while the shaders build or when what the step writes is not made.</returns>
    public SsrRays? Render(in RenderFrame frame, RenderGraph graph, in SsrRayInputs input)
    {
        GBuffer gbuffer = input.GBuffer;
        bool hasReflectionLight = input.Reflections is not null;
        // A capture view keeps the light of its environment: a reflection within a reflection costs more than it shows.
        if (gbuffer.View.CaptureOf is not null || !_gpu.IsReady(frame, _rays, _ssr))
            return null;

        RenderView view = gbuffer.View;
        GpuTexture hits = _gpu.GetTransientTexture(
            frame,
            new TextureDescription("SSR hits", view.Size.Width, view.Size.Height, GpuFormat.R16G16Unorm)
        );
        GpuSampler linear = _gpu.GetSampler(frame, Samplers.LinearClamp);
        GpuSampler nearest = _gpu.GetSampler(frame, Samplers.NearestClamp);
        ImageRef environmentVisibility = graph.Write(SurfaceImages.EnvironmentVisibility, view.Size);
        SsrConstants row = CreateRayConstants(gbuffer, hasReflectionLight, linear, nearest) with
        {
            Hits = hits.Id,
            EnvironmentVisibility = environmentVisibility,
            Layers = gbuffer.Layers.Id,
        };
        GpuBuffer constants = _gpu.GetConstants(frame, "SSR ray constants", row);
        if (frame.LacksResource)
            return null;

        graph
            .Compute("Screen-space reflection rays", _rays, new GpuConstants(constants.Id), DeferredStage.Lighting)
            .Reads(constants, view.Row, gbuffer.Depth, gbuffer.Normal, gbuffer.Albedo)
            .Reads(gbuffer.Metallic)
            .Reads(gbuffer.Layers)
            .Writes(hits)
            .Writes(environmentVisibility)
            .DispatchOver(view.Size.Width, view.Size.Height);

        return new SsrRays(hits, hasReflectionLight);
    }

    /// <summary>
    /// The second step: the light at the hits, added to the lit picture.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in SsrInputs input)
    {
        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        GpuTexture lit = gbuffer.Final;
        GpuTexture source = _gpu.GetTransientTexture(
            frame,
            new TextureDescription(
                "SSR color",
                view.Size.Width,
                view.Size.Height,
                GpuFormat.R16G16B16A16Sfloat,
                TextureUsages.Sampled | TextureUsages.CopyDestination
            )
        );
        GpuSampler linear = _gpu.GetSampler(frame, Samplers.LinearClamp);
        SsrConstants row = CreateRayConstants(
            gbuffer,
            input.Rays.HasReflectionLight,
            linear,
            _gpu.GetSampler(frame, Samplers.NearestClamp)
        ) with
        {
            ColorTexture = source.Id,
            ColorTarget = lit.Id,
            ColorSampler = linear.Id,
            Hits = input.Rays.Hits.Id,
            IsRaw = frame.DebugView == _rawView ? 1u : 0u,
        };
        GpuBuffer constants = _gpu.GetConstants(frame, "SSR constants", row);
        if (frame.LacksResource)
            return;

        // Bevy's post_process_write: the rays sample a copy of the picture, and the pass writes the picture.
        graph.Copy(lit, source, DeferredStage.Reflections);
        graph
            .Compute("Screen-space reflections", _ssr, new GpuConstants(constants.Id), DeferredStage.Reflections)
            .Reads(constants, view.Row, source, gbuffer.Depth, gbuffer.Normal)
            .Reads(gbuffer.Albedo, gbuffer.Metallic)
            .Reads(input.Rays.Hits)
            .Writes(lit)
            .DispatchOver(view.Size.Width, view.Size.Height);
    }

    /// <summary>
    /// Creates the constants with what the ray of a pixel is drawn from: the settings, the view, the depth and the
    /// G-buffer. The two passes get the same values, so each draws the same ray.
    /// </summary>
    private static SsrConstants CreateRayConstants(
        in GBuffer gbuffer,
        bool hasReflectionLight,
        GpuSampler linear,
        GpuSampler nearest
    )
    {
        RenderView view = gbuffer.View;

        return new SsrConstants
        {
            Settings = hasReflectionLight ? _settingsWithReflections : _settings,
            View = view.Row.Id,
            DepthPrepassTexture = gbuffer.Depth.Id,
            DepthLinearSampler = linear.Id,
            DepthNearestSampler = nearest.Id,
            Normal = gbuffer.Normal.Id,
            Albedo = gbuffer.Albedo.Id,
            Metallic = gbuffer.Metallic.Id,
        };
    }
}

/// <summary>
/// What the first step takes for each view: its G-buffer, and the light of a reflections gem when one lights the
/// smooth surfaces.
/// </summary>
public readonly record struct SsrRayInputs(GBuffer GBuffer, ReflectionLight? Reflections);

/// <summary>
/// What the second step takes for each view: its G-buffer and the rays of the first step.
/// </summary>
public readonly record struct SsrInputs(GBuffer GBuffer, SsrRays Rays);
