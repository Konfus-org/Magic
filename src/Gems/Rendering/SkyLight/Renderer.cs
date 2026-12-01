using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.ForwardRendering;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.SkyLight;

/// <summary>
/// What the sky's light takes once a frame: the sky cube, and the scene for its frame count.
/// </summary>
public readonly record struct SkyLightInputs(SkyCube Cube, GpuScene Scene);

/// <summary>
/// Filters the sky cube into the light that the surfaces get from the sky: a diffuse irradiance map and a specular
/// radiance map with a mip level for each roughness. The forward shading reads them through
/// <c>ForwardRendering/EnvironmentMap.slang</c>.
/// </summary>
/// <remarks>
/// <para>
/// A port of Bevy's <c>GeneratedEnvironmentMapLight</c> in crates/bevy_pbr/src/light_probe/generate.rs, Bevy v0.20.1,
/// MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md): <c>downsampling_system</c> and
/// <c>filtering_system</c> with the constants of <c>prepare_generated_environment_map_bind_groups</c>. Its passes run
/// in Bevy's order: the copy of the cube's level 0, the two passes of the single-pass downsampling, the GGX filter of
/// each level of the specular map, and the irradiance of the 32 by 32 diffuse map. The diffuse light is that cube map
/// of irradiance, as Bevy makes it: Bevy has no spherical harmonics.
/// </para>
/// <para>
/// Changes from the source: Bevy filters every frame; here the filter runs only when the cube's version changes or the
/// step did not run in the frame before, and the maps keep their light in between. Magic has no cube textures, so each
/// map is six faces side by side in a 2D texture: the environment with its mip chain, and each output with a border
/// of one texel round each face, a texture for each level of the specular map (see
/// <c>ForwardRendering/EnvironmentMap.slang</c>). The second pass of the downsampling runs only when the environment
/// has levels for it. The intensity is 1, as the sky is in nits.
/// </para>
/// </remarks>
public sealed class Renderer : IRender<SkyLightInputs, ForwardRendering.SkyLight>
{
    /// <summary>
    /// The texels along an edge of a face of Bevy's diffuse map.
    /// </summary>
    private const int DiffuseFaceSize = 32;

    /// <summary>
    /// Bevy's samples for each texel of the diffuse map: "32 phi, 32 theta = 1024 samples total".
    /// </summary>
    private const uint IrradianceSampleCount = 1024;

    /// <summary>
    /// The most levels of the environment: Bevy's downsampling writes up to level 12.
    /// </summary>
    private const int MaxLevels = 13;

    private const GpuFormat Format = GpuFormat.R16G16B16A16Sfloat;

    private readonly IGraphicsApi _gpu;

    private readonly ShaderEntry _copy;

    private readonly ShaderEntry _downsampleFirst;

    private readonly ShaderEntry _downsampleSecond;

    private readonly ShaderEntry _radiance;

    private readonly ShaderEntry _irradiance;

    /// <summary>
    /// The names of the textures of the specular map's levels, made once so that a frame formats no string.
    /// </summary>
    private readonly string[] _specularNames = new string[MaxLevels];

    private readonly GpuTexture[] _specular = new GpuTexture[MaxLevels];

    /// <summary>
    /// The rows of the filter's constants: one for each level of the specular map, then the diffuse map's.
    /// </summary>
    private readonly FilteringConstants[] _rows = new FilteringConstants[MaxLevels + 1];

    /// <summary>
    /// What the forward shading reads: the constants, the diffuse map, then each level of the specular map.
    /// </summary>
    private readonly GpuResource[] _reads = new GpuResource[MaxLevels + 2];

    /// <summary>
    /// The cube that the maps were last filtered from.
    /// </summary>
    private SkyCube? _filtered;

    /// <summary>
    /// The scene's frame in which the step last ran.
    /// </summary>
    private uint _frame;

    internal Renderer(AssetManager assets, IGraphicsApi gpu)
    {
        _gpu = gpu;
        _copy = PassShaders.GetEntry(assets, "SkyLight/Copy", "copy");
        _downsampleFirst = PassShaders.GetEntry(assets, "SkyLight/Downsample", "downsample_first");
        _downsampleSecond = PassShaders.GetEntry(assets, "SkyLight/Downsample", "downsample_second");
        _radiance = PassShaders.GetEntry(assets, "SkyLight/EnvironmentFilter", "generate_radiance_map");
        _irradiance = PassShaders.GetEntry(assets, "SkyLight/EnvironmentFilter", "generate_irradiance_map");
        for (int level = 0; level < MaxLevels; level++)
        {
            _specularNames[level] = $"Sky light specular {level}";
        }
    }

    /// <summary>
    /// Records the filter when the sky changed, and gives the maps to the forward shading.
    /// </summary>
    /// <returns>
    /// The sky's light, or none while its shaders build, or when the cube cannot be filtered or what it writes is not
    /// made.
    /// </returns>
    public ForwardRendering.SkyLight? Render(in RenderFrame frame, RenderGraph graph, in SkyLightInputs input)
    {
        GpuState state = _gpu.GetState(_copy, _downsampleFirst, _downsampleSecond, _radiance, _irradiance);
        if (state == GpuState.Failed)
            frame.Fail(RenderFailure.Shader, "The sky's light is not filtered", "a shader of SkyLight was not built.");

        if (state != GpuState.Ready)
            return null;

        SkyCube cube = input.Cube;
        int size = cube.FaceSize;
        if (!BitOperations.IsPow2(size) || size < 2 || size > 1 << (MaxLevels - 1))
        {
            frame.Fail(
                RenderFailure.Pass,
                "The sky's light is not filtered",
                "the sky cube's faces are not a power of two from 2 to 4096 texels."
            );

            return null;
        }

        int levels = BitOperations.Log2((uint)size) + 1;
        Result<GpuTexture> environment = _gpu.GetTexture(
            new TextureDescription("Sky light environment", 6 * size, size, Format, Levels: levels)
        );
        Result<GpuTexture> diffuse = _gpu.GetTexture(
            new TextureDescription("Sky light diffuse", 6 * (DiffuseFaceSize + 2), DiffuseFaceSize + 2, Format)
        );
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription("Sky light constants", Unsafe.SizeOf<EnvironmentMapConstants>())
        );
        Result<GpuBuffer> rows = _gpu.GetBuffer(
            new BufferDescription("Sky light filter constants", _rows.Length * Unsafe.SizeOf<FilteringConstants>())
        );
        Result<GpuSampler> sampler = _gpu.GetSampler(new SamplerDescription { Wrap = TextureWrap.Clamp });
        Result asked = Result.FindFailure(environment, diffuse, constants, rows, sampler);
        for (int level = 0; level < levels && asked.Ok; level++)
        {
            int block = (size >> level) + 2;
            Result<GpuTexture> specular = _gpu.GetTexture(
                new TextureDescription(_specularNames[level], 6 * block, block, Format)
            );
            asked = specular;
            _specular[level] = specular.Value;
        }

        if (!asked.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The sky's light is not filtered", asked.Error);

            return null;
        }

        // Bevy's light_probes fields of the view's environment map.
        EnvironmentMapConstants row = new()
        {
            DiffuseEnvironmentMap = diffuse.Value.Id,
            EnvironmentMapSampler = sampler.Value.Id,
            DiffuseFaceSize = DiffuseFaceSize,
            SpecularFaceSize = (uint)size,
            SmallestSpecularMipLevelForView = (uint)(levels - 1),
            IntensityForView = 1,
        };
        for (int level = 0; level < levels; level++)
        {
            row.SpecularEnvironmentMaps[level] = _specular[level].Id;
        }

        if (!graph.Upload(constants.Value, [row]))
        {
            frame.Fail(RenderFailure.Resource, "The sky's light is not filtered", "no room to upload.");

            return null;
        }

        // The maps keep their light while the cube is the same and the step ran in the frame before.
        bool isKept =
            _filtered is { } last
            && last.Version == cube.Version
            && last.Texture == cube.Texture
            && input.Scene.FrameCount == _frame + 1;
        _frame = input.Scene.FrameCount;
        if (!isKept)
        {
            if (!Filter(graph, cube, environment.Value, diffuse.Value, rows.Value, sampler.Value, levels))
            {
                frame.Fail(RenderFailure.Resource, "The sky's light is not filtered", "no room to upload.");

                return null;
            }

            _filtered = cube;
        }

        _reads[0] = constants.Value;
        _reads[1] = diffuse.Value;
        for (int level = 0; level < levels; level++)
        {
            _reads[level + 2] = _specular[level];
        }

        return new ForwardRendering.SkyLight(constants.Value, _reads.AsMemory(0, levels + 2));
    }

    /// <summary>
    /// A row of the filter that reads <paramref name="environment"/> and writes <paramref name="output"/>, whose faces
    /// are <paramref name="outputFaceSize"/> texels without their border.
    /// </summary>
    private static FilteringConstants CreateRow(
        GpuTexture environment,
        GpuSampler sampler,
        int size,
        int levels,
        GpuTexture output,
        int outputFaceSize
    ) =>
        new()
        {
            InputTexture = environment.Id,
            InputSampler = sampler.Id,
            InputFaceSize = (uint)size,
            InputLevels = (uint)levels,
            OutputTexture = output.Id,
            OutputFaceSize = (uint)outputFaceSize,
        };

    /// <summary>
    /// Records Bevy's <c>downsampling_system</c> and <c>filtering_system</c> for <paramref name="cube"/>.
    /// </summary>
    /// <returns>False when the filter's constants find no room to upload.</returns>
    private bool Filter(
        RenderGraph graph,
        in SkyCube cube,
        GpuTexture environment,
        GpuTexture diffuse,
        GpuBuffer rows,
        GpuSampler sampler,
        int levels
    )
    {
        int size = cube.FaceSize;

        // prepare_generated_environment_map_bind_groups: the roughness of each level goes from 0 at level 0 to 1 at the
        // last, and the samples double for each quarter of the roughness.
        for (int level = 0; level < levels; level++)
        {
            float roughness = level / (float)(levels - 1);
            _rows[level] = CreateRow(environment, sampler, size, levels, _specular[level], size >> level) with
            {
                SampleCount = 32u * (1u << (int)(roughness * 4)),
                Roughness = roughness,
            };
        }

        _rows[levels] = CreateRow(environment, sampler, size, levels, diffuse, DiffuseFaceSize) with
        {
            SampleCount = IrradianceSampleCount,
            Roughness = 1,
        };
        if (!graph.Upload(rows, _rows.AsSpan(0, levels + 1)))
            return false;

        // downsampling_system: the copy of level 0, then the two passes of the single-pass downsampling. Bevy's mips is
        // the count of levels after level 0.
        graph
            .Compute(
                "Copy sky light environment",
                _copy,
                new GpuConstants(cube.Texture.Id, environment.Id, (uint)size),
                ForwardStages.Lighting
            )
            .Reads(cube.Texture)
            .Writes(environment, 0)
            .DispatchOver(size, size, 6);
        GpuConstants downsampling = new(environment.Id, (uint)(levels - 1), (uint)size);
        ComputePass first = graph.Compute(
            "Downsample sky light environment, first pass",
            _downsampleFirst,
            downsampling,
            ForwardStages.Lighting
        );
        for (int level = 0; level < Math.Min(levels, 7); level++)
        {
            first = first.Writes(environment, level);
        }

        uint firstGroups = (uint)((size + 63) / 64);
        first.Dispatch(firstGroups, firstGroups, 6);
        if (levels > 7)
        {
            ComputePass second = graph.Compute(
                "Downsample sky light environment, second pass",
                _downsampleSecond,
                downsampling,
                ForwardStages.Lighting
            );
            for (int level = 6; level < levels; level++)
            {
                second = second.Writes(environment, level);
            }

            uint secondGroups = (uint)((size + 255) / 256);
            second.Dispatch(secondGroups, secondGroups, 6);
        }

        // filtering_system: the radiance of each level of the specular map, then the irradiance of the diffuse map.
        for (int level = 0; level < levels; level++)
        {
            int block = (size >> level) + 2;
            graph
                .Compute(
                    "Filter sky light specular",
                    _radiance,
                    new GpuConstants(rows.Id, (uint)level),
                    ForwardStages.Lighting
                )
                .Reads(rows, environment)
                .Writes(_specular[level])
                .DispatchOver(block, block, 6);
        }

        graph
            .Compute(
                "Filter sky light diffuse",
                _irradiance,
                new GpuConstants(rows.Id, (uint)levels),
                ForwardStages.Lighting
            )
            .Reads(rows, environment)
            .Writes(diffuse)
            .DispatchOver(DiffuseFaceSize + 2, DiffuseFaceSize + 2, 6);

        return true;
    }
}

/// <summary>
/// The twin of <c>FilteringConstants</c> in <c>SkyLight/EnvironmentFilter.slang</c>: Bevy's
/// <c>FilteringConstants</c>, with the heap ids and the sizes of the filter's input and output.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct FilteringConstants
{
    public uint SampleCount;
    public float Roughness;
    public uint InputTexture;
    public uint InputSampler;
    public uint InputFaceSize;
    public uint InputLevels;
    public uint OutputTexture;
    public uint OutputFaceSize;
}

/// <summary>
/// The twin of <c>EnvironmentMapConstants</c> in <c>ForwardRendering/EnvironmentMap.slang</c>: what the forward
/// shading reads.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct EnvironmentMapConstants
{
    public uint DiffuseEnvironmentMap;
    public uint EnvironmentMapSampler;
    public uint DiffuseFaceSize;
    public uint SpecularFaceSize;
    public uint SmallestSpecularMipLevelForView;
    public float IntensityForView;
    public SpecularLevels SpecularEnvironmentMaps;
}

/// <summary>
/// The heap ids of the textures of the specular map's levels: <c>ENVIRONMENT_MAP_MAX_LEVELS</c> of
/// <c>ForwardRendering/EnvironmentMap.slang</c>.
/// </summary>
[InlineArray(13)]
internal struct SpecularLevels
{
    private uint _level;
}
