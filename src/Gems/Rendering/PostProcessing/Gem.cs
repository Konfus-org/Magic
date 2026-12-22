using Magic.DeferredRendering;
using Magic.Graphics.Gpu;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.PostProcessing;

public static class Gem
{
    public static void Register(GemBuilder gem) =>
        gem.EntryPoint(static services => new EntryPoint(
                services.Get<GpuMaterials>(),
                services.Get<IShaderCompiler>(),
                services.Get<Assets>()
            ))
            .StepFrom<GpuWorld>(static made => made.Effects)
            .Step(static made => made.Effects)
            .StepFrom<VolumesViewInputs>(
                static made => made.Effects,
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<GpuWorld>(), inputs.Get<CameraView>())
            )
            .Step(static made => made.Renderer, static inputs => new(inputs.Get<CameraView>(), inputs.Get<Picture>()));
}
