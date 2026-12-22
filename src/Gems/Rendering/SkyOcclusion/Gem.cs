using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.SkyOcclusion;

public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(SkyOcclusionJson.Default);
        gem.Settings<SkyOcclusionSettings>(
            new("Rendering.SkyOcclusion")
            {
                Restart =
                [
                    nameof(SkyOcclusionSettings.HeightAbove),
                    nameof(SkyOcclusionSettings.HeightRange),
                    nameof(SkyOcclusionSettings.RedrawDistance),
                    nameof(SkyOcclusionSettings.NormalOffset),
                    nameof(SkyOcclusionSettings.Falloff),
                    nameof(SkyOcclusionSettings.UnderBias),
                    nameof(SkyOcclusionSettings.HorizonReach),
                    nameof(SkyOcclusionSettings.OwnSlopeLeastUp),
                ],
            }
        );
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<SkyOcclusionSettings>(),
                services.Get<Assets>(),
                services.Get<DebugViews>()
            ))
            .Step(static made => made.Renderer, static inputs => new(inputs.Get<RenderView>(), inputs.Get<GpuWorld>()))
            .StepFrom(
                static made => made.Renderer,
                static inputs =>
                    new(
                        inputs.Get<GBuffer>(),
                        inputs.Get<GpuWorld>(),
                        inputs.Get<AuxiliaryViews>(),
                        inputs.Get<DrawLists>()
                    )
            );
    }
}
