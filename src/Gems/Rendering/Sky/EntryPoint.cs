using Magic.Assets;
using Magic.Graphics;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Sky;

/// <summary>
/// The gem: its <see cref="Renderer"/> draws the world's sky with Godot's ProceduralSkyMaterial, behind each view and
/// into the sky cube that the gems of the light read.
/// </summary>
public sealed class EntryPoint(AssetManager assets, IGraphicsApi gpu) : Disposable, IGem
{
    public Renderer Renderer { get; } = new(assets, gpu);
}
