using System.Numerics;
using System.Runtime.CompilerServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Media;

namespace Magic.ProceduralSky;

/// <summary>
/// Draws the sky cube and filters it into the light that the surfaces get from the sky.
/// </summary>
/// <remarks>
/// <para>
/// The light is a diffuse irradiance map and a specular radiance map with a mip level for each roughness. The shading
/// reads them through <c>DeferredRendering/EnvironmentLight.slang</c>. Render thread.
/// </para>
/// <para>
/// The filter is the renderer's <see cref="EnvironmentFilter"/>, a port of <c>GeneratedEnvironmentMapLight</c> of Bevy
/// v0.20.1 (https://github.com/bevyengine/bevy), crates/bevy_pbr/src/light_probe/generate.rs (THIRD-PARTY-NOTICES.md).
/// Changes from the source: Bevy copies a cube texture into level 0 of the environment; here the sky's shader draws
/// the sky cube there, with no disc (<c>RenderSkyCube</c> of <c>Sky/ProceduralSky.slang</c>). Bevy filters every
/// frame; here the passes run only when a map does not hold the light of the sky's constants, which the render graph
/// tells, and the maps keep their light in between. A sun that turns less than a texel of the cube keeps the maps of
/// the last filter.
/// </para>
/// </remarks>
internal sealed class SkyLight
{
    // Texels along an edge of a face of the sky cube. The sky's light is filtered from it, so a larger cube costs
    // more each time the sky changes. It must be a power of two, from 2 to 4096 (EnvironmentFilter).
    private const int CubeFaceSize = 256;

    private readonly ShaderEntry _renderCube;

    private readonly EnvironmentFilter _filter;

    // The sky's constants that the cube was last drawn from, or null before the first.
    private SkyConstants? _filtered;

    internal SkyLight(Assets assets)
    {
        _renderCube = ShaderEntry.Create(assets, "ProceduralSky/ProceduralSky", "RenderSkyCube");
        _filter = new EnvironmentFilter(assets, "Sky light", CubeFaceSize, true);
    }

    /// <summary>
    /// Records the sky cube and its filter when the sky changed, and gives the maps to the shading.
    /// </summary>
    /// <param name="frame">The frame of the step.</param>
    /// <param name="graph">The graph that takes the passes.</param>
    /// <param name="sky">The sky's constants without the cube.</param>
    /// <returns>The sky's light, or none while its shaders build, or when what it writes is not made.</returns>
    public EnvironmentLight? Render(in RenderFrame frame, RenderGraph graph, SkyConstants sky)
    {
        if (!graph.IsReady(frame, _renderCube) || !_filter.IsReady(frame, graph))
            return null;

        // The constants to draw and filter the cube from: those of the last filter while the sun turned less than a
        // texel of the cube from them and nothing else changed. So a day that moves the sun filters again when the sky
        // in the cube moves by a texel, not in each frame.
        if (
            _filtered is { } last
            && sky with { Light0Direction = last.Light0Direction } == last
            && Vector3.Dot(sky.Light0Direction, last.Light0Direction) >= _filter.TexelAngleCosine
        )
        {
            sky = last;
        }
        else
        {
            _filtered = sky;
        }

        // The sky cube is level 0 of the environment.
        Kept<GpuTexture> kept = _filter.GetEnvironment(frame, graph, sky);
        GpuTexture environment = kept.Resource;
        GpuBuffer cubeConstants = graph.GetBuffer(
            frame,
            new BufferDescription(SkyResources.SkyCubeConstants, Unsafe.SizeOf<SkyConstants>())
        );

        bool isStale = kept.IsStale || _filter.IsLightStale(frame, graph);
        if (isStale)
            graph.Upload(frame, cubeConstants, [sky with { Cube = environment, FaceSize = CubeFaceSize }]);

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
}
