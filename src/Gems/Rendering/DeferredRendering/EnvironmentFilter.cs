using System.Linq;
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
/// a mip level for each roughness, and a diffuse irradiance map when it is asked for.
/// </summary>
/// <remarks>
/// <para>
/// A gem writes level 0 of the environment, the cube, and records the filter: all of it in one frame, or a part of it
/// in each frame of a few (<see cref="FilterPart"/>). Render thread.
/// </para>
/// <para>
/// A port of Bevy's <c>GeneratedEnvironmentMapLight</c> in <c>light_probe/generate.rs</c>
/// (https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_pbr/src/light_probe/generate.rs), Bevy v0.20.1,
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
/// <param name="assets">The assets that hold the filter's shaders.</param>
/// <param name="name">The start of the names of the filter's resources.</param>
/// <param name="faceSize">
/// The texels along an edge of a face of the cube: a power of two, from 2 to 4096. Bevy's downsampling writes up to
/// level 12, and <see cref="SpecularLevels"/> holds that many levels of the specular map.
/// </param>
/// <param name="hasDiffuse">
/// Whether the light has a diffuse map, which costs 1024 samples for each of its texels.
/// </param>
public sealed class EnvironmentFilter(Assets assets, string name, int faceSize, bool hasDiffuse)
{
    // The texels along an edge of a face of Bevy's diffuse map.
    private const int DiffuseFaceSize = 32;

    // Bevy's samples for each texel of the diffuse map: "32 phi, 32 theta = 1024 samples total".
    private const uint IrradianceSampleCount = 1024;

    private const GpuFormat Format = GpuFormat.R16G16B16A16Sfloat;

    private const int FaceCount = 6;

    // Texels along an edge of the largest face of the specular map that _radianceSplit filters. A level
    // this small has too few texels for a thread each to fill the GPU, and its samples are the most.
    private const int SplitFaceSize = 16;

    private readonly ShaderEntry _downsampleFirst = ShaderEntry.Create(
        assets,
        "DeferredRendering/Downsample",
        "DownsampleFirst"
    );

    private readonly ShaderEntry _downsampleSecond = ShaderEntry.Create(
        assets,
        "DeferredRendering/Downsample",
        "DownsampleSecond"
    );

    private readonly ShaderEntry _radiance = ShaderEntry.Create(
        assets,
        "DeferredRendering/EnvironmentFilter",
        "GenerateRadianceMap"
    );

    private readonly ShaderEntry _radianceSplit = ShaderEntry.Create(
        assets,
        "DeferredRendering/EnvironmentFilter",
        "GenerateRadianceMapSplit"
    );

    private readonly ShaderEntry _irradiance = ShaderEntry.Create(
        assets,
        "DeferredRendering/EnvironmentFilter",
        "GenerateIrradianceMap"
    );

    private readonly ResourceHandle<GpuTexture> _environment = new($"{name} environment");

    private readonly ResourceHandle<GpuTexture> _diffuse = new($"{name} diffuse");

    private readonly ResourceHandle<GpuBuffer> _rows = new($"{name} filter constants");

    private readonly ResourceHandle<GpuBuffer> _constants = new($"{name} constants");

    // The textures of the specular map's levels, made once so that a frame formats no string.
    private readonly ResourceHandle<GpuTexture>[] _specular =
    [
        .. Enumerable
            .Range(0, BitOperations.Log2((uint)faceSize) + 1)
            .Select(level => new ResourceHandle<GpuTexture>($"{name} specular {level}")),
    ];

    private readonly FilterPart[] _whole =
    [
        .. Enumerable
            .Range(0, BitOperations.Log2((uint)faceSize) + (hasDiffuse ? 2 : 1))
            .Select(static row => new FilterPart(row, 0, FaceCount)),
    ];

    /// <summary>
    /// The mip levels of the environment: the cube at level 0, down to a face of one texel.
    /// </summary>
    public int Levels => _specular.Length;

    /// <summary>
    /// The cosine of the angle of a texel of the cube at level 0: a face spans a quarter turn across its texels.
    /// </summary>
    /// <remarks>
    /// A light that turns less than this moves in the cube by less than a texel.
    /// </remarks>
    public float TexelAngleCosine => MathF.Cos(MathF.PI / 2 / faceSize);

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
    /// Gets the environment of a cube that is made from nothing that changes.
    /// </summary>
    /// <remarks>
    /// See <see cref="GetEnvironment{TFrom}(in RenderFrame, RenderGraph, in TFrom)"/>.
    /// </remarks>
    public Kept<GpuTexture> GetEnvironment(in RenderFrame frame, RenderGraph graph) =>
        graph.GetKept(frame, DescribeEnvironment());

    /// <summary>
    /// Whether a map of the light holds nothing that the filter made, so that all of it must be filtered.
    /// </summary>
    public bool IsLightStale(in RenderFrame frame, RenderGraph graph) =>
        GetMaps(frame, graph, stackalloc GpuTexture[Levels + 1]);

    /// <summary>
    /// Records a part of the filter of <paramref name="environment"/> in <paramref name="stage"/>: its mip chain when
    /// <paramref name="isDownsampled"/>, then each of <paramref name="parts"/>.
    /// </summary>
    /// <remarks>
    /// What the frame does not filter keeps the light that it was last filtered to. It gives the maps to the shading.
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
            new BufferDescription(_rows, (Levels + 1) * Unsafe.SizeOf<FilteringConstants>())
        );
        GpuSampler sampler = graph.GetSampler(frame, Samplers.TrilinearClamp);

        // Bevy's light_probes fields of the view's environment map.
        EnvironmentLightConstants row = new()
        {
            DiffuseEnvironmentMap = maps[Levels].Id,
            EnvironmentMapSampler = sampler.Id,
            DiffuseFaceSize = DiffuseFaceSize,
            SpecularFaceSize = (uint)faceSize,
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
            // One row for each level of the specular map, then the diffuse map's.
            Span<FilteringConstants> filterRows = stackalloc FilteringConstants[Levels + 1];
            FillRows(filterRows, environment, maps, sampler);
            graph.Upload<FilteringConstants>(rows, filterRows);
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

    // Gets the maps of the light for the frame's view into maps, in the order of the rows: each
    // level of the specular map, then the diffuse map, or none.
    // Returns: Whether one of them is stale.
    private bool GetMaps(in RenderFrame frame, RenderGraph graph, Span<GpuTexture> maps)
    {
        bool isStale = false;
        for (int map = 0; map < _whole.Length; map++)
        {
            bool isDiffuse = map == Levels;
            int block = (isDiffuse ? DiffuseFaceSize : faceSize >> map) + 2;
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
        new(_environment, 6 * faceSize, faceSize, Format, LevelCount: Levels);

    // A row of the filter that reads environment and writes output, whose faces
    // are outputFaceSize texels without their border.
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
            InputFaceSize = (uint)faceSize,
            InputLevels = (uint)Levels,
            OutputTexture = output.Id,
            OutputFaceSize = (uint)outputFaceSize,
        };

    // Sets rows to the rows of the filter that reads environment: one for each level of the specular map,
    // then one for the diffuse map.
    private void FillRows(
        Span<FilteringConstants> rows,
        GpuTexture environment,
        ReadOnlySpan<GpuTexture> maps,
        GpuSampler sampler
    )
    {
        // prepare_generated_environment_map_bind_groups: the roughness of each level goes from 0 at level 0 to 1 at the
        // last, and the samples double for each quarter of the roughness.
        for (int level = 0; level < Levels; level++)
        {
            float roughness = level / (float)(Levels - 1);
            rows[level] = CreateRow(environment, sampler, maps[level], faceSize >> level) with
            {
                SampleCount = 32u * (1u << (int)(roughness * 4)),
                Roughness = roughness,
            };
        }

        rows[Levels] = CreateRow(environment, sampler, maps[Levels], DiffuseFaceSize) with
        {
            SampleCount = IrradianceSampleCount,
            Roughness = 1,
        };
    }

    // Records Bevy's downsampling_system for environment, whose level 0 the gem
    // wrote. Bevy's mips is the count of levels after level 0.
    private void Downsample(RenderGraph graph, GpuTexture environment, RenderStage stage)
    {
        GpuConstants downsampling = new(environment.Id, (uint)(Levels - 1), (uint)faceSize);
        ComputePass first = graph.Compute("Downsample environment, first pass", _downsampleFirst, downsampling, stage);
        for (int level = 0; level < Math.Min(Levels, 7); level++)
        {
            first = first.Writes(environment, level);
        }

        uint firstGroups = (uint)(faceSize + 63) / 64;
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

        uint secondGroups = (uint)(faceSize + 255) / 256;
        second.Dispatch(secondGroups, secondGroups, FaceCount);
    }

    // Records a part of Bevy's filtering_system: the radiance of some faces of a level of the specular map, or
    // the irradiance of some faces of the diffuse map. A part outside the maps records nothing.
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
            int levelFaceSize = faceSize >> part.Row;
            int block = levelFaceSize + 2;
            // Level 0 is a mirror, which a thread for each texel copies.
            if (part.Row > 0 && levelFaceSize <= SplitFaceSize)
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
        else if (part.Row == Levels && hasDiffuse)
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
