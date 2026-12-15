using System.Numerics;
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
/// <para>
/// A port of Bevy's <c>GeneratedEnvironmentMapLight</c> in crates/bevy_pbr/src/light_probe/generate.rs, Bevy v0.20.1,
/// MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md): <c>downsampling_system</c> and
/// <c>filtering_system</c> with the constants of <c>prepare_generated_environment_map_bind_groups</c>. Its passes run
/// in Bevy's order: level 0 of the environment, the two passes of the single-pass downsampling, the GGX filter of
/// each level of the specular map, and the irradiance of the 32 by 32 diffuse map. The diffuse light is that cube map
/// of irradiance, as Bevy makes it: Bevy has no spherical harmonics.
/// </para>
/// <para>
/// Changes from the source: Bevy copies a cube texture into level 0 of the environment; here the sky's shader draws
/// the sky cube there, with no disc (<c>RenderSkyCube</c> of <c>Sky/ProceduralSky.slang</c>). Bevy filters every
/// frame; here the passes run only when the sky's constants change or the step did not run in the frame before, and
/// the maps keep their light in between. Magic has no cube textures, so each map is six faces side by side in a 2D
/// texture: the environment with its mip chain, and each output with a border of one texel round each face, a texture
/// for each level of the specular map (see <c>DeferredRendering/EnvironmentLight.slang</c>). The second pass of the
/// downsampling runs only when the environment has levels for it. The intensity is 1, as the sky is in nits.
/// </para>
/// </remarks>
internal sealed class SkyLight
{
    /// <summary>
    /// Texels along an edge of a face of the sky cube. The sky's light is filtered from it, so a larger cube costs
    /// more each time the sky changes.
    /// </summary>
    /// <remarks>
    /// It must be a power of two, from 2 to 4096: Bevy's downsampling writes up to level 12, and
    /// <see cref="SpecularLevels"/> holds that many levels of the specular map.
    /// </remarks>
    private const int CubeFaceSize = 256;

    /// <summary>
    /// The texels along an edge of a face of Bevy's diffuse map.
    /// </summary>
    private const int DiffuseFaceSize = 32;

    /// <summary>
    /// Bevy's samples for each texel of the diffuse map: "32 phi, 32 theta = 1024 samples total".
    /// </summary>
    private const uint IrradianceSampleCount = 1024;

    private const GpuFormat Format = GpuFormat.R16G16B16A16Sfloat;

    private readonly GpuResources _gpu;

    private readonly ShaderEntry _renderCube;

    private readonly ShaderEntry _downsampleFirst;

    private readonly ShaderEntry _downsampleSecond;

    private readonly ShaderEntry _radiance;

    private readonly ShaderEntry _irradiance;

    /// <summary>
    /// The names of the textures of the specular map's levels, made once so that a frame formats no string.
    /// </summary>
    private readonly string[] _specularNames = new string[Levels];

    private readonly GpuTexture[] _specular = new GpuTexture[Levels];

    /// <summary>
    /// The rows of the filter's constants: one for each level of the specular map, then the diffuse map's.
    /// </summary>
    private readonly FilteringConstants[] _rows = new FilteringConstants[Levels + 1];

    /// <summary>
    /// The constants that the sky cube was last drawn with, and that the maps were filtered from.
    /// </summary>
    private SkyConstants _filtered;

    /// <summary>
    /// The world's frame in which the step last ran.
    /// </summary>
    private LastRun _frame;

    public SkyLight(Assets assets, GpuResources gpu)
    {
        _gpu = gpu;
        _renderCube = ShaderEntry.Create(assets, "Sky/ProceduralSky", "RenderSkyCube");
        _downsampleFirst = ShaderEntry.Create(assets, "Sky/Downsample", "DownsampleFirst");
        _downsampleSecond = ShaderEntry.Create(assets, "Sky/Downsample", "DownsampleSecond");
        _radiance = ShaderEntry.Create(assets, "Sky/EnvironmentFilter", "GenerateRadianceMap");
        _irradiance = ShaderEntry.Create(assets, "Sky/EnvironmentFilter", "GenerateIrradianceMap");
        for (int level = 0; level < Levels; level++)
        {
            _specularNames[level] = $"Sky light specular {level}";
        }
    }

    /// <summary>
    /// The mip levels of the environment: the sky cube at level 0, down to a face of one texel.
    /// </summary>
    private static int Levels => BitOperations.Log2(CubeFaceSize) + 1;

    /// <summary>
    /// Records the sky cube of <paramref name="sky"/>, the sky's constants without the cube, and its filter when the
    /// sky changed, and gives the maps to the shading. <paramref name="frameCount"/> counts the world's frames.
    /// </summary>
    /// <returns>The sky's light, or none while its shaders build, or when what it writes is not made.</returns>
    public EnvironmentLight? Render(in RenderFrame frame, RenderGraph graph, SkyConstants sky, uint frameCount)
    {
        if (!_gpu.IsReady(frame, _renderCube, _downsampleFirst, _downsampleSecond, _radiance, _irradiance))
            return null;

        // The sky cube is level 0 of the environment.
        GpuTexture environment = _gpu.GetTexture(
            frame,
            new TextureDescription("Sky light environment", 6 * CubeFaceSize, CubeFaceSize, Format, Levels: Levels)
        );
        GpuTexture diffuse = _gpu.GetTexture(
            frame,
            new TextureDescription("Sky light diffuse", 6 * (DiffuseFaceSize + 2), DiffuseFaceSize + 2, Format)
        );
        GpuBuffer rows = _gpu.GetBuffer(
            frame,
            new BufferDescription("Sky light filter constants", _rows.Length * Unsafe.SizeOf<FilteringConstants>())
        );
        GpuBuffer cubeConstants = _gpu.GetBuffer(
            frame,
            new BufferDescription("Sky cube constants", Unsafe.SizeOf<SkyConstants>())
        );
        GpuSampler sampler = _gpu.GetSampler(frame, Samplers.TrilinearClamp);
        for (int level = 0; level < Levels; level++)
        {
            int block = (CubeFaceSize >> level) + 2;
            _specular[level] = _gpu.GetTexture(
                frame,
                new TextureDescription(_specularNames[level], 6 * block, block, Format)
            );
        }

        // Bevy's light_probes fields of the view's environment map.
        EnvironmentLightConstants row = new()
        {
            DiffuseEnvironmentMap = diffuse.Id,
            EnvironmentMapSampler = sampler.Id,
            DiffuseFaceSize = DiffuseFaceSize,
            SpecularFaceSize = CubeFaceSize,
            SmallestSpecularMipLevelForView = (uint)(Levels - 1),
            IntensityForView = 1,
        };
        for (int level = 0; level < Levels; level++)
        {
            row.SpecularEnvironmentMaps[level] = _specular[level].Id;
        }

        GpuBuffer constants = _gpu.GetConstants(frame, "Sky light constants", row);

        // The sky cube and the maps keep their light while the sky is the same and the step ran in the frame before.
        SkyConstants cube = sky with
        {
            Cube = environment.Id,
            FaceSize = CubeFaceSize,
        };
        bool isKept = cube == _filtered && _frame.IsFrameBefore(frameCount);
        if (!isKept)
        {
            FillRows(environment, diffuse, sampler);
            _gpu.Upload(cubeConstants, [cube]);
            _gpu.Upload(rows, _rows);
        }

        if (frame.LacksResource)
            return null;

        if (!isKept)
        {
            Filter(graph, cubeConstants, environment, diffuse, rows);
            _filtered = cube;
        }

        _frame = new LastRun(frameCount);

        // What the shading reads with the constants: the diffuse map, then each level of the specular map.
        Span<GpuResource> reads = stackalloc GpuResource[Levels + 1];
        reads[0] = diffuse;
        for (int level = 0; level < Levels; level++)
        {
            reads[level + 1] = _specular[level];
        }

        graph.Link(constants, reads);

        return new EnvironmentLight(constants);
    }

    /// <summary>
    /// A row of the filter that reads <paramref name="environment"/> and writes <paramref name="output"/>, whose faces
    /// are <paramref name="outputFaceSize"/> texels without their border.
    /// </summary>
    private static FilteringConstants CreateRow(
        GpuTexture environment,
        GpuSampler sampler,
        GpuTexture output,
        int outputFaceSize
    ) =>
        new()
        {
            InputTexture = environment.Id,
            InputSampler = sampler.Id,
            InputFaceSize = CubeFaceSize,
            InputLevels = (uint)Levels,
            OutputTexture = output.Id,
            OutputFaceSize = (uint)outputFaceSize,
        };

    /// <summary>
    /// Sets the rows of the filter that reads <paramref name="environment"/>: one for each level of the specular map,
    /// then one for the diffuse map.
    /// </summary>
    private void FillRows(GpuTexture environment, GpuTexture diffuse, GpuSampler sampler)
    {
        // prepare_generated_environment_map_bind_groups: the roughness of each level goes from 0 at level 0 to 1 at the
        // last, and the samples double for each quarter of the roughness.
        for (int level = 0; level < Levels; level++)
        {
            float roughness = level / (float)(Levels - 1);
            _rows[level] = CreateRow(environment, sampler, _specular[level], CubeFaceSize >> level) with
            {
                SampleCount = 32u * (1u << (int)(roughness * 4)),
                Roughness = roughness,
            };
        }

        _rows[Levels] = CreateRow(environment, sampler, diffuse, DiffuseFaceSize) with
        {
            SampleCount = IrradianceSampleCount,
            Roughness = 1,
        };
    }

    /// <summary>
    /// Records the sky cube that <paramref name="cubeConstants"/> draws, and Bevy's <c>downsampling_system</c> and
    /// <c>filtering_system</c> for it.
    /// </summary>
    private void Filter(
        RenderGraph graph,
        GpuBuffer cubeConstants,
        GpuTexture environment,
        GpuTexture diffuse,
        GpuBuffer rows
    )
    {
        // downsampling_system: the sky cube in place of Bevy's copy of level 0, then the two passes of the single-pass
        // downsampling. Bevy's mips is the count of levels after level 0.
        graph
            .Compute("Render sky cube", _renderCube, new GpuConstants(cubeConstants.Id), DeferredStage.Lighting)
            .Reads(cubeConstants)
            .Writes(environment, 0)
            .DispatchOver(6 * CubeFaceSize, CubeFaceSize);
        GpuConstants downsampling = new(environment.Id, (uint)(Levels - 1), CubeFaceSize);
        ComputePass first = graph.Compute(
            "Downsample sky light environment, first pass",
            _downsampleFirst,
            downsampling,
            DeferredStage.Lighting
        );
        for (int level = 0; level < Math.Min(Levels, 7); level++)
        {
            first = first.Writes(environment, level);
        }

        uint firstGroups = (CubeFaceSize + 63) / 64;
        first.Dispatch(firstGroups, firstGroups, 6);
        if (Levels > 7)
        {
            ComputePass second = graph.Compute(
                "Downsample sky light environment, second pass",
                _downsampleSecond,
                downsampling,
                DeferredStage.Lighting
            );
            for (int level = 6; level < Levels; level++)
            {
                second = second.Writes(environment, level);
            }

            uint secondGroups = (CubeFaceSize + 255) / 256;
            second.Dispatch(secondGroups, secondGroups, 6);
        }

        // filtering_system: the radiance of each level of the specular map, then the irradiance of the diffuse map.
        for (int level = 0; level < Levels; level++)
        {
            int block = (CubeFaceSize >> level) + 2;
            graph
                .Compute(
                    "Filter sky light specular",
                    _radiance,
                    new GpuConstants(rows.Id, (uint)level),
                    DeferredStage.Lighting
                )
                .Reads(rows, environment)
                .Writes(_specular[level])
                .DispatchOver(block, block, 6);
        }

        graph
            .Compute(
                "Filter sky light diffuse",
                _irradiance,
                new GpuConstants(rows.Id, (uint)Levels),
                DeferredStage.Lighting
            )
            .Reads(rows, environment)
            .Writes(diffuse)
            .DispatchOver(DiffuseFaceSize + 2, DiffuseFaceSize + 2, 6);
    }
}
