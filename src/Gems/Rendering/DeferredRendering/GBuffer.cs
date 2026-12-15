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
    /// The tiles of the transparency's layers, which the light of the layers draws from, or none when the view has no
    /// transparent surface.
    /// </summary>
    internal GpuBuffer LayerTiles { get; init; }

    /// <summary>
    /// The targets of a pass that draws surfaces into the G-buffer: the targets of <c>PrepassTargets</c> of
    /// <c>DeferredRendering/GBuffer.slang</c>, in its order, and the depth.
    /// </summary>
    public GpuRenderTargets GetTargets(TargetLoad load) =>
        new()
        {
            Colors =
            [
                new GpuTarget { Texture = Normal, Load = load },
                new GpuTarget { Texture = Motion, Load = load },
                new GpuTarget { Texture = Albedo, Load = load },
                new GpuTarget { Texture = Metallic, Load = load },
                new GpuTarget { Texture = Emission, Load = load },
            ],
            Depth = new GpuTarget { Texture = Depth, Load = load },
        };
}
