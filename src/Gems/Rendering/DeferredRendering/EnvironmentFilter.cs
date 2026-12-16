using System.Numerics;
using System.Runtime.CompilerServices;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Media;

namespace Magic.DeferredRendering;

/// <summary>
/// Filters a cube of light into the <see cref="EnvironmentLight"/> that the shading reads: a specular radiance map with
/// a mip level for each roughness, and a diffuse irradiance map when it is asked for. A gem writes level 0 of
/// the environment, the cube, and records the filter: all of it in one frame, or a part of it in each frame of a few
/// (<see cref="FilterPart"/>). Render thread.
/// </summary>
/// <remarks>
/// <para>
/// A port of Bevy's <c>GeneratedEnvironmentMapLight</c> in crates/bevy_pbr/src/light_probe/generate.rs, Bevy v0.20.1,
/// MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md): <c>downsampling_system</c> and
/// <c>filtering_system</c> with the constants of <c>prepare_generated_environment_map_bind_groups</c>. Its passes run
/// in Bevy's order: the two passes of the single-pass downsampling, the GGX filter of each level of the specular map,
/// and the irradiance of the 32 by 32 diffuse map.
/// </para>
/// <para>
/// Changes from the source: Magic has no cube textures, so each map is six faces side by side in a 2D texture, in the
/// order +X, -X, +Y, -Y, +Z, -Z: the environment with its mip chain, and each output with a border of one texel round
/// each face, a texture for each level of the specular map (see <c>DeferredRendering/EnvironmentLight.slang</c>). The
/// second pass of the downsampling runs only when the environment has levels for it. A light with no diffuse map
/// leaves it out. The intensity is 1, as the cube is in nits.
/// </para>
/// </remarks>
public sealed class EnvironmentFilter
{
    /// <summary>
    /// The texels along an edge of a face of Bevy's diffuse map.
    /// </summary>
    private const int DiffuseFaceSize = 32;

    /// <summary>
    /// Bevy's samples for each texel of the diffuse map: "32 phi, 32 theta = 1024 samples total".
    /// </summary>
    private const uint IrradianceSampleCount = 1024;

    private const GpuFormat Format = GpuFormat.R16G16B16A16Sfloat;

    private const int FaceCount = 6;

    private readonly GpuResources _gpu;

    private readonly ShaderEntry _downsampleFirst;

    private readonly ShaderEntry _downsampleSecond;

    private readonly ShaderEntry _radiance;

    private readonly ShaderEntry _irradiance;

    private readonly int _faceSize;

    private readonly bool _hasDiffuse;

    private readonly string _environmentName;

    private readonly string _diffuseName;

    private readonly string _rowsName;

    private readonly string _constantsName;

    /// <summary>
    /// The names of the textures of the specular map's levels, made once so that a frame formats no string.
    /// </summary>
    private readonly string[] _specularNames;

    private readonly GpuTexture[] _specular;

    /// <summary>
    /// The rows of the filter's constants: one for each level of the specular map, then the diffuse map's.
    /// </summary>
    private readonly FilteringConstants[] _rows;

    private readonly FilterPart[] _whole;

    /// <summary>
    /// Makes the filter of a cube whose faces are <paramref name="faceSize"/> texels, with its resources named after
    /// <paramref name="name"/>.
    /// </summary>
    /// <param name="assets">The assets that hold the filter's shaders.</param>
    /// <param name="gpu">The GPU's resources, which the filter asks for its maps.</param>
    /// <param name="name">The start of the names of the filter's resources.</param>
    /// <param name="faceSize">
    /// A power of two, from 2 to 4096: Bevy's downsampling writes up to level 12, and <see cref="SpecularLevels"/>
    /// holds that many levels of the specular map.
    /// </param>
    /// <param name="hasDiffuse">
    /// Whether the light has a diffuse map, which costs 1024 samples for each of its texels.
    /// </param>
    public EnvironmentFilter(Assets assets, GpuResources gpu, string name, int faceSize, bool hasDiffuse)
    {
        _gpu = gpu;
        _faceSize = faceSize;
        _hasDiffuse = hasDiffuse;
        _downsampleFirst = ShaderEntry.Create(assets, "DeferredRendering/Downsample", "DownsampleFirst");
        _downsampleSecond = ShaderEntry.Create(assets, "DeferredRendering/Downsample", "DownsampleSecond");
        _radiance = ShaderEntry.Create(assets, "DeferredRendering/EnvironmentFilter", "GenerateRadianceMap");
        _irradiance = ShaderEntry.Create(assets, "DeferredRendering/EnvironmentFilter", "GenerateIrradianceMap");
        _environmentName = $"{name} environment";
        _diffuseName = $"{name} diffuse";
        _rowsName = $"{name} filter constants";
        _constantsName = $"{name} constants";
        _specularNames = new string[Levels];
        _specular = new GpuTexture[Levels];
        _rows = new FilteringConstants[Levels + 1];
        _whole = new FilterPart[hasDiffuse ? Levels + 1 : Levels];
        for (int row = 0; row < _whole.Length; row++)
        {
            _whole[row] = new FilterPart(row, 0, FaceCount);
        }
        for (int level = 0; level < Levels; level++)
        {
            _specularNames[level] = $"{name} specular {level}";
        }
    }

    /// <summary>
    /// The mip levels of the environment: the cube at level 0, down to a face of one texel.
    /// </summary>
    public int Levels => BitOperations.Log2((uint)_faceSize) + 1;

    /// <summary>
    /// The parts of the whole filter: every face of each level of the specular map, then of the diffuse map.
    /// </summary>
    public ReadOnlySpan<FilterPart> Whole => _whole;

    /// <summary>
    /// Whether the filter's shaders are built.
    /// </summary>
    public bool IsReady(in RenderFrame frame) =>
        _gpu.IsReady(frame, _downsampleFirst, _downsampleSecond, _radiance, _irradiance);

    /// <summary> The environment that a gem writes the cube into, at level 0, before <see cref="Render"/> filters it:
    /// six faces of the filter's face size side by side, in nits, with the mip chain that the filter makes.
    /// </summary>
    public GpuTexture GetEnvironment(in RenderFrame frame) =>
        _gpu.GetTexture(
            frame,
            new TextureDescription(_environmentName, 6 * _faceSize, _faceSize, Format, Levels: Levels)
        );

    /// <summary>
    /// Records a part of the filter of <paramref name="environment"/> in <paramref name="stage"/>: its mip chain when
    /// <paramref name="isDownsampled"/>, then each of <paramref name="parts"/>. What the frame does not filter keeps
    /// the light that it was last filtered to. It gives the maps to the shading.
    /// </summary>
    /// <remarks>
    /// The parts of a frame read the mip chain as the last downsampling left it, so a gem that spreads the filter
    /// downsamples in the frame of its first part.
    /// </remarks>
    /// <returns>The light, or none when what it writes is not made.</returns>
    public EnvironmentLight? Render(
        in RenderFrame frame,
        RenderGraph graph,
        GpuTexture environment,
        bool isDownsampled,
        ReadOnlySpan<FilterPart> parts,
        RenderStage stage
    )
    {
        bool isFiltered = isDownsampled || !parts.IsEmpty;
        GpuTexture diffuse = _hasDiffuse
            ? _gpu.GetTexture(
                frame,
                new TextureDescription(_diffuseName, 6 * (DiffuseFaceSize + 2), DiffuseFaceSize + 2, Format)
            )
            : GpuTexture.None;
        GpuBuffer rows = _gpu.GetBuffer(
            frame,
            new BufferDescription(_rowsName, _rows.Length * Unsafe.SizeOf<FilteringConstants>())
        );
        GpuSampler sampler = _gpu.GetSampler(frame, Samplers.TrilinearClamp);
        for (int level = 0; level < Levels; level++)
        {
            int block = (_faceSize >> level) + 2;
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
            SpecularFaceSize = (uint)_faceSize,
            SmallestSpecularMipLevelForView = (uint)(Levels - 1),
            IntensityForView = 1,
        };
        for (int level = 0; level < Levels; level++)
        {
            row.SpecularEnvironmentMaps[level] = _specular[level].Id;
        }

        GpuBuffer constants = _gpu.GetConstants(frame, _constantsName, row);
        if (isFiltered)
        {
            FillRows(environment, diffuse, sampler);
            _gpu.Upload(rows, _rows);
        }

        if (frame.LacksResource)
            return null;

        if (isDownsampled)
            Downsample(graph, environment, stage);

        foreach (FilterPart part in parts)
        {
            RecordPart(graph, environment, diffuse, rows, part, stage);
        }

        // What the shading reads with the constants: the diffuse map, then each level of the specular map.
        Span<GpuResource> reads = stackalloc GpuResource[Levels + 1];
        reads[0] = diffuse;
        for (int level = 0; level < Levels; level++)
        {
            reads[level + 1] = _specular[level];
        }

        graph.Link(constants, _hasDiffuse ? reads : reads[1..]);

        return new EnvironmentLight(constants);
    }

    /// <summary>
    /// A row of the filter that reads <paramref name="environment"/> and writes <paramref name="output"/>, whose faces
    /// are <paramref name="outputFaceSize"/> texels without their border.
    /// </summary>
    private FilteringConstants CreateRow(
        GpuTexture environment,
        GpuSampler sampler,
        GpuTexture output,
        int outputFaceSize
    ) =>
        new()
        {
            InputTexture = environment.Id,
            InputSampler = sampler.Id,
            InputFaceSize = (uint)_faceSize,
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
            _rows[level] = CreateRow(environment, sampler, _specular[level], _faceSize >> level) with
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

    /// <summary> Records Bevy's <c>downsampling_system</c> for <paramref name="environment"/>, whose level 0 the gem
    /// wrote. Bevy's mips is the count of levels after level 0.
    /// </summary>
    private void Downsample(RenderGraph graph, GpuTexture environment, RenderStage stage)
    {
        GpuConstants downsampling = new(environment.Id, (uint)(Levels - 1), (uint)_faceSize);
        ComputePass first = graph.Compute("Downsample environment, first pass", _downsampleFirst, downsampling, stage);
        for (int level = 0; level < Math.Min(Levels, 7); level++)
        {
            first = first.Writes(environment, level);
        }

        uint firstGroups = (uint)(_faceSize + 63) / 64;
        first.Dispatch(firstGroups, firstGroups, FaceCount);
        if (Levels <= 7)
            return;

        ComputePass second = graph.Compute(
            "Downsample environment, second pass",
            _downsampleSecond,
            downsampling,
            stage
        );
        for (int level = 6; level < Levels; level++)
        {
            second = second.Writes(environment, level);
        }

        uint secondGroups = (uint)(_faceSize + 255) / 256;
        second.Dispatch(secondGroups, secondGroups, FaceCount);
    }

    /// <summary>
    /// Records a part of Bevy's <c>filtering_system</c>: the radiance of some faces of a level of the specular map, or
    /// the irradiance of some faces of the diffuse map. A part outside the maps records nothing.
    /// </summary>
    private void RecordPart(
        RenderGraph graph,
        GpuTexture environment,
        GpuTexture diffuse,
        GpuBuffer rows,
        FilterPart part,
        RenderStage stage
    )
    {
        int firstFace = Math.Clamp(part.FirstFace, 0, FaceCount);
        int faceCount = Math.Clamp(part.FaceCount, 0, FaceCount - firstFace);
        if (faceCount == 0)
            return;

        GpuConstants header = new(rows.Id, (uint)part.Row, (uint)firstFace);
        if (part.Row >= 0 && part.Row < Levels)
        {
            int block = (_faceSize >> part.Row) + 2;
            graph
                .Compute("Filter environment specular", _radiance, header, stage)
                .Reads(rows, environment)
                .Writes(_specular[part.Row])
                .DispatchOver(block, block, faceCount);
        }
        else if (part.Row == Levels && _hasDiffuse)
        {
            graph
                .Compute("Filter environment diffuse", _irradiance, header, stage)
                .Reads(rows, environment)
                .Writes(diffuse)
                .DispatchOver(DiffuseFaceSize + 2, DiffuseFaceSize + 2, faceCount);
        }
    }
}

/// <summary>
/// A part of the work of an <see cref="EnvironmentFilter"/>: some faces of one of its maps.
/// </summary>
/// <param name="Row">A level of the specular map, or the count of its levels for the diffuse map.</param>
/// <param name="FirstFace">The first face to filter, in the order +X, -X, +Y, -Y, +Z, -Z.</param>
/// <param name="FaceCount">The faces to filter from it.</param>
public readonly record struct FilterPart(int Row, int FirstFace, int FaceCount);
