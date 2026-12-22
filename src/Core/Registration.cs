using Magic.Graphics.Output;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Projects;

namespace Magic;

/// <summary>
/// What Core itself gives the engine, described as a gem describes itself: its components, its asset types and its
/// settings.
/// </summary>
/// <remarks>
/// Core's components, asset types and JSON contracts are in their registries from the start, so that code with no
/// run, such as a tool or a test, reads them. Core's settings join the services of each run, before those of the gems.
/// </remarks>
internal static class Registration
{
    /// <summary>
    /// Core as the first gem of each run.
    /// </summary>
    public static RegisteredGem Core { get; } =
        new(
            "Core",
            "Magic",
            "The engine itself.",
            typeof(Registration).Assembly.GetName().Version ?? new Version(1, 0, 0),
            GemDescription.Describe("Core", Register),
            [],
            null
        );

    public static void Register(GemDescription gem) =>
        gem.Component(Contracts.Default.Ambiance)
            .Component(Contracts.Default.Camera)
            .Component(Contracts.Default.Contacts)
            .Component(Contracts.Default.DirectionalLight)
            .Component(Contracts.Default.Owner)
            .Component(Contracts.Default.Physics)
            .Component(Contracts.Default.PointLight)
            .Component(Contracts.Default.PostProcessing)
            .Component(Contracts.Default.RectLight)
            .Component(Contracts.Default.Reflection)
            .Component(Contracts.Default.Renderer)
            .Component(Contracts.Default.ScriptContainer)
            .Component(Contracts.Default.Sky)
            .Component(Contracts.Default.Sound)
            .Component(Contracts.Default.SpotLight)
            .Component(Contracts.Default.Tags)
            .Component(Contracts.Default.Transform)
            .Component(Contracts.Default.Volume)
            .Asset<Audio>()
            .Asset(new JsonAssetFile<Curve>(".curve"))
            .Asset<Domain>()
            .Asset<Font>()
            .Asset(new JsonAssetFile<Icon>(".icon"))
            .Asset(new JsonAssetFile<Material>(".mat"))
            .Asset<Model>()
            .Asset<Prefab>()
            .Asset(new JsonAssetFile<RenderTexture>(".rtex"))
            .Asset<Script>()
            .Asset(new ShaderFile())
            .Asset<Texture>()
            .Settings(Contracts.Default.ViewSettings, "Rendering")
            .Settings(Contracts.Default.UpscalingSettings, "Rendering.Upscaling")
            .Settings(Contracts.Default.OutputSettings, "Rendering.Output")
            .Settings(Contracts.Default.TextureSettings, "Rendering.Textures")
            .Settings(static services => services.Get<DebugViews>(), Contracts.Default.DebugViews, "DebugViews");
}
