using Magic.DeferredRendering;
using Magic.Graphics.Gpu;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;

namespace Magic.PostProcessing;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Provides(static services => new VolumeEffects(
                services.Get<GpuMaterials>(),
                services.Get<IShaderCompiler>(),
                services.Get<Assets>()
            ))
            .Provides(static services => new Renderer(services.Get<Assets>(), services.Get<GpuMaterials>()))
            .Render<VolumeEffects, GpuWorld>()
            .Render<VolumeEffects, RenderView, CameraView>()
            .Render<VolumeEffects, VolumesViewInputs>(static inputs =>
                new(inputs.Get<GBuffer>(), inputs.Get<GpuWorld>(), inputs.Get<CameraView>())
            )
            .Render<Renderer, PostInputs, Picture>(static inputs =>
                new(inputs.Get<CameraView>(), inputs.Get<Picture>())
            );
}
