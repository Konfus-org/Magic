using System.Numerics;
using System.Runtime.CompilerServices;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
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

    /// <summary>
    /// Texels along an edge of the largest face of the specular map that <see cref="_radianceSplit"/> filters. A level
    /// this small has too few texels for a thread each to fill the GPU, and its samples are the most.
    /// </summary>
    private const int SplitFaceSize = 16;

    private readonly ShaderEntry _downsampleFirst;

    private readonly ShaderEntry _downsampleSecond;

    private readonly ShaderEntry _radiance;

    private readonly ShaderEntry _radianceSplit;

    private readonly ShaderEntry _irradiance;

    private readonly int _faceSize;

    private readonly bool _hasDiffuse;

    private readonly ResourceHandle<GpuTexture> _environment;

    private readonly ResourceHandle<GpuTexture> _diffuse;

    private readonly ResourceHandle<GpuBuffer> _rowsId;

    private readonly ResourceHandle<GpuBuffer> _constants;

    /// <summary>
    /// The textures of the specular map's levels, made once so that a frame formats no string.
    /// </summary>
    private readonly ResourceHandle<GpuTexture>[] _specular;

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
    /// <param name="name">The start of the names of the filter's resources.</param>
    /// <param name="faceSize">
    /// A power of two, from 2 to 4096: Bevy's downsampling writes up to level 12, and <see cref="SpecularLevels"/>
    /// holds that many levels of the specular map.
    /// </param>
    /// <param name="hasDiffuse">
    /// Whether the light has a diffuse map, which costs 1024 samples for each of its texels.
    /// </param>
    public EnvironmentFilter(Assets assets, string name, int faceSize, bool hasDiffuse)
    {
        _faceSize = faceSize;
        _hasDiffuse = hasDiffuse;
        _downsampleFirst = ShaderEntry.Create(assets, "DeferredRendering/Downsample", "DownsampleFirst");
        _downsampleSecond = ShaderEntry.Create(assets, "DeferredRendering/Downsample", "DownsampleSecond");
        _radiance = ShaderEntry.Create(assets, "DeferredRendering/EnvironmentFilter", "GenerateRadianceMap");
        _radianceSplit = ShaderEntry.Create(assets, "DeferredRendering/EnvironmentFilter", "GenerateRadianceMapSplit");
        _irradiance = ShaderEntry.Create(assets, "DeferredRendering/EnvironmentFilter", "GenerateIrradianceMap");
        _environment = new ResourceHandle<GpuTexture>($"{name} environment");
        _diffuse = new ResourceHandle<GpuTexture>($"{name} diffuse");
        _rowsId = new ResourceHandle<GpuBuffer>($"{name} filter constants");
        _constants = new ResourceHandle<GpuBuffer>($"{name} constants");
        _specular = new ResourceHandle<GpuTexture>[Levels];
        _rows = new FilteringConstants[Levels + 1];
        _whole = new FilterPart[hasDiffuse ? Levels + 1 : Levels];
        for (int row = 0; row < _whole.Length; row++)
        {
            _whole[row] = new FilterPart(row, 0, FaceCount);
        }
        for (int level = 0; level < Levels; level++)
        {
            _specular[level] = new ResourceHandle<GpuTexture>($"{name} specular {level}");
        }
    }

    /// <summary>
    /// The mip levels of the environment: the cube at level 0, down to a face of one texel.
    /// </summary>
    public int Levels => BitOperations.Log2((uint)_faceSize) + 1;

    /// <summary>
    /// The cosine of the angle of a texel of the cube at level 0: a face spans a quarter turn across its texels. A
    /// light that turns less than this moves in the cube by less than a texel.
    /// </summary>
    public float TexelAngleCosine => MathF.Cos(MathF.PI / 2 / _faceSize);

    /// <summary>
    /// The parts of the whole filter: every face of each level of the specular map, then of the diffuse map.
    /// </summary>
    public ReadOnlySpan<FilterPart> Whole => _whole;

    /// <summary>
    /// Whether the filter's shaders are built.
    /// </summary>
    public bool IsReady(in RenderFrame frame, RenderGraph graph) =>
        graph.IsReady(frame, _downsampleFirst, _downsampleSecond, _radiance, _radianceSplit, _irradiance);

    /// <summary>
    /// Gets the environment that a gem writes the cube into, at level 0, before <see cref="Render"/> filters it: six
    /// faces of the filter's face size side by side, in nits, with the mip chain that the filter makes.
    /// </summary>
    /// <remarks>
    /// It is stale when it does not hold a cube of <paramref name="madeFrom"/>
    /// (<see cref="RenderGraph.GetKept{TFrom}(in RenderFrame, in TextureDescription, in TFrom)"/>). Then the light that
    /// the filter keeps is not of that cube either, so the gem draws the cube and filters all of it again.
    /// </remarks>
    public Kept<GpuTexture> GetEnvironment<TFrom>(in RenderFrame frame, RenderGraph graph, in TFrom madeFrom)
        where TFrom : struct, IEquatable<TFrom> => graph.GetKept(frame, DescribeEnvironment(), madeFrom);

    /// <summary>
    /// Gets the environment of a cube that is made from nothing that changes. See
    /// <see cref="GetEnvironment{TFrom}(in RenderFrame, RenderGraph, in TFrom)"/>.
    /// </summary>
    public Kept<GpuTexture> GetEnvironment(in RenderFrame frame, RenderGraph graph) =>
        graph.GetKept(frame, DescribeEnvironment());

    /// <summary>
    /// Whether a map of the light holds nothing that the filter made, so that all of it must be filtered.
    /// </summary>
    public bool IsLightStale(in RenderFrame frame, RenderGraph graph) =>
        GetMaps(frame, graph, stackalloc GpuTexture[Levels + 1]);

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
        Span<GpuTexture> maps = stackalloc GpuTexture[Levels + 1];
        GetMaps(frame, graph, maps);
        GpuBuffer rows = graph.GetBuffer(
            frame,
            new BufferDescription(_rowsId, _rows.Length * Unsafe.SizeOf<FilteringConstants>())
        );
        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);

        // Bevy's light_probes fields of the view's environment map.
        EnvironmentLightConstants row = new()
        {
            DiffuseEnvironmentMap = maps[Levels].Id,
            EnvironmentMapSampler = sampler.Id,
            DiffuseFaceSize = DiffuseFaceSize,
            SpecularFaceSize = (uint)_faceSize,
            SmallestSpecularMipLevelForView = (uint)(Levels - 1),
            IntensityForView = 1,
        };
        for (int level = 0; level < Levels; level++)
        {
            row.SpecularEnvironmentMaps[level] = maps[level].Id;
        }

        GpuBuffer constants = graph.GetConstants(frame, _constants, row);
        if (isFiltered)
        {
            FillRows(environment, maps, sampler);
            graph.Upload(rows, _rows);
        }

        if (frame.LacksResource)
            return null;

        if (isDownsampled)
            Downsample(graph, environment, stage);

        foreach (FilterPart part in parts)
        {
            RecordPart(graph, environment, maps, rows, part, stage);
        }

        // What the shading reads with the constants.
        Span<Resource> reads = stackalloc Resource[_whole.Length];
        for (int map = 0; map < reads.Length; map++)
        {
            reads[map] = maps[map];
        }

        graph.Link(constants, reads);

        return new EnvironmentLight(constants);
    }

    /// <summary>
    /// Gets the maps of the light for the frame's view into <paramref name="maps"/>, in the order of the rows: each
    /// level of the specular map, then the diffuse map, or none.
    /// </summary>
    /// <returns>Whether one of them is stale.</returns>
    private bool GetMaps(in RenderFrame frame, RenderGraph graph, Span<GpuTexture> maps)
    {
        bool isStale = false;
        for (int map = 0; map < _whole.Length; map++)
        {
            bool isDiffuse = map == Levels;
            int block = (isDiffuse ? DiffuseFaceSize : _faceSize >> map) + 2;
            Kept<GpuTexture> kept = graph.GetKept(
                frame,
                new TextureDescription(isDiffuse ? _diffuse : _specular[map], 6 * block, block, Format)
            );
            maps[map] = kept.Resource;
            isStale |= kept.IsStale;
        }

        return isStale;
    }

    private TextureDescription DescribeEnvironment() =>
        new(_environment, 6 * _faceSize, _faceSize, Format, Levels: Levels);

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
    private void FillRows(GpuTexture environment, ReadOnlySpan<GpuTexture> maps, GpuSampler sampler)
    {
        // prepare_generated_environment_map_bind_groups: the roughness of each level goes from 0 at level 0 to 1 at the
        // last, and the samples double for each quarter of the roughness.
        for (int level = 0; level < Levels; level++)
        {
            float roughness = level / (float)(Levels - 1);
            _rows[level] = CreateRow(environment, sampler, maps[level], _faceSize >> level) with
            {
                SampleCount = 32u * (1u << (int)(roughness * 4)),
                Roughness = roughness,
            };
        }

        _rows[Levels] = CreateRow(environment, sampler, maps[Levels], DiffuseFaceSize) with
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
        ReadOnlySpan<GpuTexture> maps,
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
            int faceSize = _faceSize >> part.Row;
            int block = faceSize + 2;
            // Level 0 is a mirror, which a thread for each texel copies.
            if (part.Row > 0 && faceSize <= SplitFaceSize)
            {
                graph
                    .Compute("Filter environment specular", _radianceSplit, header, stage)
                    .Reads(rows, environment)
                    .Writes(maps[part.Row])
                    .Dispatch((uint)block, (uint)block, (uint)faceCount);
            }
            else
            {
                graph
                    .Compute("Filter environment specular", _radiance, header, stage)
                    .Reads(rows, environment)
                    .Writes(maps[part.Row])
                    .DispatchOver(block, block, faceCount);
            }
        }
        else if (part.Row == Levels && _hasDiffuse)
        {
            graph
                .Compute("Filter environment diffuse", _irradiance, header, stage)
                .Reads(rows, environment)
                .Writes(maps[Levels])
                .Dispatch(DiffuseFaceSize + 2, DiffuseFaceSize + 2, (uint)faceCount);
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
