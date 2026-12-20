using System.Numerics;
using System.Runtime.CompilerServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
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
/// frame; here the passes run only when a map does not hold the light of the sky's constants, which the render graph
/// tells, and the maps keep their light in between. A sun that turns less than a texel of the cube keeps the maps of
/// the last filter (<see cref="GetFilteredSky"/>).
/// </remarks>
internal sealed class SkyLight(Assets assets)
{
    /// <summary>
    /// Texels along an edge of a face of the sky cube. The sky's light is filtered from it, so a larger cube costs
    /// more each time the sky changes. It must be a power of two, from 2 to 4096 (<see cref="EnvironmentFilter"/>).
    /// </summary>
    private const int CubeFaceSize = 256;

    private readonly ShaderEntry _renderCube = ShaderEntry.Create(assets, "Sky/ProceduralSky", "RenderSkyCube");

    private readonly EnvironmentFilter _filter = new(assets, "Sky light", CubeFaceSize, true);

    /// <summary>
    /// The sky's constants that the cube was last drawn from, or null before the first.
    /// </summary>
    private SkyConstants? _filtered;

    /// <summary>
    /// Records the sky cube of <paramref name="sky"/>, the sky's constants without the cube, and its filter when the
    /// sky changed, and gives the maps to the shading.
    /// </summary>
    /// <returns>The sky's light, or none while its shaders build, or when what it writes is not made.</returns>
    public EnvironmentLight? Render(in RenderFrame frame, RenderGraph graph, SkyConstants sky)
    {
        if (!graph.IsReady(frame, _renderCube) || !_filter.IsReady(frame, graph))
            return null;

        sky = GetFilteredSky(sky);

        // The sky cube is level 0 of the environment.
        Kept<GpuTexture> kept = _filter.GetEnvironment(frame, graph, sky);
        GpuTexture environment = kept.Resource;
        GpuBuffer cubeConstants = graph.GetBuffer(
            frame,
            new BufferDescription(SkyResources.SkyCubeConstants, Unsafe.SizeOf<SkyConstants>())
        );

        bool isStale = kept.IsStale || _filter.IsLightStale(frame, graph);
        if (isStale)
            graph.Upload(cubeConstants, [sky with { Cube = environment.Id, FaceSize = CubeFaceSize }]);

        if (frame.LacksResource)
            return null;

        if (isStale)
        {
            graph
                .Compute("Render sky cube", _renderCube, new GpuConstants(cubeConstants.Id), DeferredStage.Lighting)
                .Reads(cubeConstants)
                .Writes(environment, 0)
                .DispatchOver(6 * CubeFaceSize, CubeFaceSize);
        }

        return _filter.Render(frame, graph, environment, isStale, isStale ? _filter.Whole : [], DeferredStage.Lighting);
    }

    /// <summary>
    /// The constants to draw and filter the cube from: those of the last filter while the sun turned less than a texel
    /// of the cube from them and nothing else changed, else <paramref name="sky"/>. So a day that moves the sun
    /// filters again when the sky in the cube moves by a texel, not in each frame.
    /// </summary>
    private SkyConstants GetFilteredSky(SkyConstants sky)
    {
        if (
            _filtered is { } last
            && sky with { Light0Direction = last.Light0Direction } == last
            && Vector3.Dot(sky.Light0Direction, last.Light0Direction) >= _filter.TexelAngleCosine
        )
        {
            return last;
        }

        _filtered = sky;

        return sky;
    }
}
