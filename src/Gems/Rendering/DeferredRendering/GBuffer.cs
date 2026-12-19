using System.Collections.Immutable;
using Magic.Graphics.Api;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;

namespace Magic.DeferredRendering;

/// <summary>
/// The images of one of Core's views that the renderer draws, and what a gem needs to read them or to draw into
/// them: the G-buffer that the prepass drew, the lit picture, and the transparency's layers.
/// </summary>
/// <remarks>
/// A gem that reads or writes one of the images takes the record and uses its member.
/// </remarks>
public readonly record struct GBuffer
{
    /// <summary>
    /// Core's view: its targets, its row and its matrices.
    /// </summary>
    public required RenderView View { get; init; }

    /// <summary>
    /// The lit picture of the view, HDR, with the camera's exposure: the lighting writes the light of the surfaces
    /// into it, with their emissive light. A gem that draws over the lit surfaces writes it.
    /// </summary>
    public required GpuTexture Final { get; init; }

    /// <summary>
    /// The prepass normal, as n * 0.5 + 0.5, and in its 2 bits of alpha the flags of
    /// <c>DeferredRendering/GBuffer.slang</c>: 2/3 for a porous instance (<see cref="InstanceBits.Porous"/>), and 1/3
    /// more for a stand-in such as a proxy. A pass that rebuilds the surfaces from the depths leaves the pixels with a
    /// flag, as they are not solid in the depths.
    /// </summary>
    public required GpuTexture Normal { get; init; }

    /// <summary>
    /// The prepass's first word of the G-buffer: the base colour in sRGB, and in alpha the perceptual roughness.
    /// </summary>
    public required GpuTexture Albedo { get; init; }

    /// <summary>
    /// The prepass's third word of the G-buffer: the reflectance, the metallic and the occlusion, and in alpha the
    /// diffuse transmission.
    /// </summary>
    public required GpuTexture Metallic { get; init; }

    /// <summary>
    /// The prepass's second word of the G-buffer: the emissive light, with the exposure. In a debug view it holds what
    /// the prepass shows of the emissive light.
    /// </summary>
    public required GpuTexture Emission { get; init; }

    /// <summary>
    /// The prepass motion, in UV units since the last frame.
    /// </summary>
    public required GpuTexture Motion { get; init; }

    /// <summary>
    /// The depth of the view, <see cref="RenderView.Depth"/>, reversed. The prepass draws it.
    /// </summary>
    public GpuTexture Depth => View.Depth;

    /// <summary>
    /// The constants that the prepass read, a <see cref="ShadingConstants"/> row, for a gem that draws more surfaces
    /// into the G-buffer.
    /// </summary>
    public GpuBuffer Constants { get; init; }

    /// <summary>
    /// The constants of the transparency's layers, a <see cref="TransparencyConstants"/> row, or none when the view
    /// has no transparent surface. <c>LoadLayerPoint</c> takes its heap id, and a pass that reads the layers reads it.
    /// </summary>
    public GpuBuffer Layers { get; init; }

    /// <summary>
    /// The colour targets of a pass that draws over <see cref="Final"/> and keeps what it holds.
    /// </summary>
    public required ImmutableArray<GpuTarget> FinalTargets { get; init; }

    /// <summary>
    /// The tiles of the transparency's layers, which the light of the layers draws from, or none when the view has no
    /// transparent surface.
    /// </summary>
    internal GpuBuffer LayerTiles { get; init; }

    /// <summary>
    /// The colour targets of a pass that clears <see cref="Final"/> and draws into it.
    /// </summary>
    internal ImmutableArray<GpuTarget> ClearedFinalTargets { get; init; }

    /// <summary>
    /// The colour targets of <see cref="GetTargets"/> that keep what they hold.
    /// </summary>
    internal ImmutableArray<GpuTarget> KeptSurfaceTargets { get; init; }

    /// <summary>
    /// The colour targets of <see cref="GetTargets"/> that are cleared.
    /// </summary>
    internal ImmutableArray<GpuTarget> ClearedSurfaceTargets { get; init; }

    /// <summary>
    /// The targets of a pass that draws surfaces into the G-buffer: the targets of <c>PrepassTargets</c> of
    /// <c>DeferredRendering/GBuffer.slang</c>, in its order, and the depth.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">When <paramref name="load"/> is not Keep or Clear.</exception>
    public GpuRenderTargets GetTargets(TargetLoad load)
    {
        if (load is not (TargetLoad.Keep or TargetLoad.Clear))
            throw new ArgumentOutOfRangeException(nameof(load), load, "A surface pass keeps or clears its targets.");

        return new GpuRenderTargets
        {
            Colors = load == TargetLoad.Clear ? ClearedSurfaceTargets : KeptSurfaceTargets,
            Depth = new GpuTarget { Texture = Depth, Load = load },
        };
    }

    /// <summary>
    /// The colour targets of a pass that draws surfaces into the G-buffer, with the load <paramref name="load"/>: the
    /// targets of <c>PrepassTargets</c> of <c>DeferredRendering/GBuffer.slang</c>, in its order.
    /// </summary>
    internal static ReadOnlySpan<GpuTarget> GetSurfaceTargets(
        Span<GpuTarget> targets,
        GpuTexture normal,
        GpuTexture motion,
        GpuTexture albedo,
        GpuTexture metallic,
        GpuTexture emission,
        TargetLoad load
    )
    {
        targets[0] = new GpuTarget { Texture = normal, Load = load };
        targets[1] = new GpuTarget { Texture = motion, Load = load };
        targets[2] = new GpuTarget { Texture = albedo, Load = load };
        targets[3] = new GpuTarget { Texture = metallic, Load = load };
        targets[4] = new GpuTarget { Texture = emission, Load = load };

        return targets[..5];
    }
}
