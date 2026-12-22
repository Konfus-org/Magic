using Magic.DeferredRendering;
using Magic.Graphics.Gpu;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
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
            .Render<GpuWorld>(static services => services.Get<VolumeEffects>())
            .Render(static services => services.Get<VolumeEffects>())
            .Render<VolumesViewInputs>(
                static services => services.Get<VolumeEffects>(),
                static inputs => new(inputs.Get<GBuffer>(), inputs.Get<GpuWorld>(), inputs.Get<CameraView>())
            )
            .Render(
                static services => services.Get<Renderer>(),
                static inputs => new(inputs.Get<CameraView>(), inputs.Get<Picture>())
            );
}
