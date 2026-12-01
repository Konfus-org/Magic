using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Upscaling;

/// <summary>
/// The gem: AMD's FidelityFX Super Resolution 2.2, which draws the world smaller and upscales each view's picture.
/// </summary>
/// <remarks>
/// <see cref="Renderer"/> jitters the views, asks for their smaller size, and upscales each view's lit picture to its
/// output size.
/// </remarks>
public sealed class EntryPoint(UpscalingSettings settings, IGraphicsApi gpu, AssetManager assets) : Disposable, IGem
{
    /// <summary>
    /// The quality mode and the sharpness. Game thread.
    /// </summary>
    public UpscalingSettings Settings { get; } = settings;

    public Renderer Renderer { get; } = new Renderer(settings, gpu, assets);
}
