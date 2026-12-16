using System.Runtime.CompilerServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Media;

namespace Magic.Sky;

/// <summary>
/// Draws the sky cube and filters it into the light that the surfaces get from the sky: a diffuse irradiance map and a
/// specular radiance map with a mip level for each roughness. The shading reads them through
/// <c>DeferredRendering/EnvironmentLight.slang</c>. Render thread.
/// </summary>
/// <remarks>
/// The filter is the renderer's <see cref="EnvironmentFilter"/>, a port of Bevy's <c>GeneratedEnvironmentMapLight</c>.
/// Changes from the source: Bevy copies a cube texture into level 0 of the environment; here the sky's shader draws
/// the sky cube there, with no disc (<c>RenderSkyCube</c> of <c>Sky/ProceduralSky.slang</c>). Bevy filters every
/// frame; here the passes run only when the sky's constants change or the step did not run in the frame before, and
/// the maps keep their light in between.
/// </remarks>
internal sealed class SkyLight(Assets assets, GpuResources gpu)
{
    /// <summary>
    /// Texels along an edge of a face of the sky cube. The sky's light is filtered from it, so a larger cube costs
    /// more each time the sky changes. It must be a power of two, from 2 to 4096 (<see cref="EnvironmentFilter"/>).
    /// </summary>
    private const int CubeFaceSize = 256;

    private readonly GpuResources _gpu = gpu;

    private readonly ShaderEntry _renderCube = ShaderEntry.Create(assets, "Sky/ProceduralSky", "RenderSkyCube");

    private readonly EnvironmentFilter _filter = new(assets, gpu, "Sky light", CubeFaceSize, true);

    /// <summary>
    /// The constants that the sky cube was last drawn with, and that the maps were filtered from.
    /// </summary>
    private SkyConstants _filtered;

    /// <summary>
    /// The world's frame in which the step last ran.
    /// </summary>
    private LastRun _frame;

    /// <summary>
    /// Records the sky cube of <paramref name="sky"/>, the sky's constants without the cube, and its filter when the
    /// sky changed, and gives the maps to the shading. <paramref name="frameCount"/> counts the world's frames.
    /// </summary>
    /// <returns>The sky's light, or none while its shaders build, or when what it writes is not made.</returns>
    public EnvironmentLight? Render(in RenderFrame frame, RenderGraph graph, SkyConstants sky, uint frameCount)
    {
        if (!_gpu.IsReady(frame, _renderCube) || !_filter.IsReady(frame))
            return null;

        // The sky cube is level 0 of the environment.
        GpuTexture environment = _filter.GetEnvironment(frame);
        GpuBuffer cubeConstants = _gpu.GetBuffer(
            frame,
            new BufferDescription("Sky cube constants", Unsafe.SizeOf<SkyConstants>())
        );

        // The sky cube and the maps keep their light while the sky is the same and the step ran in the frame before.
        SkyConstants cube = sky with
        {
            Cube = environment.Id,
            FaceSize = CubeFaceSize,
        };
        bool isKept = cube == _filtered && _frame.IsFrameBefore(frameCount);
        if (!isKept)
            _gpu.Upload(cubeConstants, [cube]);

        if (frame.LacksResource)
            return null;

        if (!isKept)
        {
            graph
                .Compute("Render sky cube", _renderCube, new GpuConstants(cubeConstants.Id), DeferredStage.Lighting)
                .Reads(cubeConstants)
                .Writes(environment, 0)
                .DispatchOver(6 * CubeFaceSize, CubeFaceSize);
        }

        EnvironmentLight? light = _filter.Render(
            frame,
            graph,
            environment,
            !isKept,
            isKept ? [] : _filter.Whole,
            DeferredStage.Lighting
        );
        if (light is null)
            return null;

        if (!isKept)
            _filtered = cube;

        _frame = new LastRun(frameCount);

        return light;
    }
}
