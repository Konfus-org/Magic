using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.Ecs.Components;
using Magic.Graphics;
using Magic.Threading;
using Magic.Utils;

namespace Magic.ForwardRendering;

/// <summary>
/// What draws a mesh: the material shader's struct, where in the frame it draws, its alpha mode and sides, whether it
/// casts shadows, the byte offset of its row in the materials buffer, its flags, and the row of the failure table
/// that it shows, or 0.
/// </summary>
internal readonly record struct MaterialDraw(
    ShaderTypeArgument Type,
    BatchPhase Phase,
    AlphaMode AlphaMode,
    bool IsDoubleSided,
    bool CastsShadows,
    uint Row,
    InstanceFlags Flags,
    uint Failure
);

/// <summary>
/// The materials on the GPU: each material shader's fields and default row, and a row for each material with the
/// params of its slot.
/// </summary>
/// <remarks>
/// A material loads on a worker at the first ask, and its shader's fields are reflected and its default row is read
/// back from the GPU once. A row is packed again when its params change or one of its textures comes. A material that
/// failed draws as a failure. Render thread.
/// </remarks>
internal sealed class Materials
{
    private const int MinPoolBytes = 1 << 16;

    private const int RowAlignment = 16;

    /// <summary>
    /// The bytes of the <see cref="GpuMaterialProperties"/> before each row.
    /// </summary>
    private const int PropertiesBytes = 48;

    private readonly AssetManager _assets;

    private readonly IGraphicsApi _gpu;

    private readonly IShaderCompiler _compiler;

    private readonly Textures _textures;

    private readonly Failures _failures;

    /// <summary>
    /// Why each material or material shader that failed did, by its id.
    /// </summary>
    private readonly Dictionary<ulong, string> _errors = [];

    private readonly Handle<Shader> _forwardModule;

    private readonly Dictionary<ulong, ShaderInfo> _shaders = [];

    private readonly Dictionary<ulong, Material?> _materials = [];

    private readonly Dictionary<MaterialInstance, RowEntry> _rows = [];

    private readonly ConcurrentQueue<(ulong Id, Result<Material> Loaded)> _loaded = new();

    private readonly ConcurrentQueue<(ulong Shader, Result<ShaderInfo> Info)> _reflected = new();

    private readonly ConcurrentQueue<(ulong Shader, byte[]? Row)> _defaults = new();

    private readonly List<byte> _pool = [];

    private readonly HashSet<ulong> _defaultsAsked = [];

    private readonly HashSet<ulong> _materialsLoading = [];

    private readonly Handle<Shader> _defaultsModule;

    public Materials(
        AssetManager assets,
        IGraphicsApi gpu,
        IShaderCompiler compiler,
        Textures textures,
        Failures failures
    )
    {
        _assets = assets;
        _failures = failures;
        _gpu = gpu;
        _compiler = compiler;
        _textures = textures;
        _forwardModule = assets.Find<Shader>("Shaders/ForwardRendering/Forward.slang");
        _defaultsModule = assets.Find<Shader>("Shaders/ForwardRendering/Materials.slang");
        Failure = new ShaderTypeArgument(_forwardModule, "FailureSurface");
        // The failures' rows are there from the start, so packing a material that failed adds none.
        foreach (ulong id in FailureMaterialIds)
        {
            _rows[new MaterialInstance { Handle = new Handle<Material>(id) }] = new RowEntry(
                uint.MaxValue,
                0,
                -1,
                default,
                false
            );
        }
    }

    /// <summary>
    /// The struct of the failures' material shader.
    /// </summary>
    public ShaderTypeArgument Failure { get; }

    public GpuBuffer Rows { get; private set; }

    /// <summary>
    /// Counts the changes of what draws a material: its shader, its row or its flags.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// How many materials and material shaders load.
    /// </summary>
    public int PendingCount { get; private set; }

    /// <summary>
    /// The ids under which the failures' rows are kept: no material asset has them.
    /// </summary>
    private static ReadOnlySpan<ulong> FailureMaterialIds => [ulong.MaxValue - 2, ulong.MaxValue - 1, ulong.MaxValue];

    /// <summary>
    /// The colours of the solid failures, as the debugging doc names them.
    /// </summary>
    private static ReadOnlySpan<float> FailureColors => [0, 0.5f, 0.5f, 1, 0, 1, 0.5f, 0, 1];

    /// <summary>
    /// What draws <paramref name="instance"/>, or false while it loads; the first ask starts to load it.
    /// </summary>
    public bool TryGet(MaterialInstance instance, out MaterialDraw draw)
    {
        draw = default;
        if (!_rows.TryGetValue(instance, out RowEntry row))
        {
            row = new RowEntry(uint.MaxValue, 0, -1, default, false);
            _rows[instance] = row;
        }

        if (row.Offset == uint.MaxValue)
            return false;

        draw = row.Draw;

        return true;
    }

    /// <summary>
    /// The module of the shader of <paramref name="effect"/>, and the params of its struct as packed, or false while
    /// it loads and when it failed; the first ask starts to load it.
    /// </summary>
    /// <remarks>
    /// The bytes hold until the next <see cref="Update"/>.
    /// </remarks>
    public bool TryGetParams(
        MaterialInstance effect,
        out ShaderTypeArgument shader,
        out EffectKind kind,
        out ReadOnlySpan<byte> bytes
    )
    {
        shader = default;
        kind = EffectKind.Point;
        bytes = default;
        // A row of no size points at the row of a failure.
        if (!TryGet(effect, out MaterialDraw draw) || _rows[effect].Size == 0)
            return false;

        shader = draw.Type;
        kind = _shaders.TryGetValue(shader.Module.Id, out ShaderInfo info) ? info.Effect : EffectKind.Point;
        bytes = CollectionsMarshal.AsSpan(_pool).Slice((int)draw.Row, _rows[effect].Size);

        return true;
    }

    /// <summary>
    /// The row of a solid failure of <paramref name="kind"/>.
    /// </summary>
    public bool TryGetFailure(FailureKind kind, out MaterialDraw draw) =>
        TryGet(new MaterialInstance { Handle = new Handle<Material>(FailureMaterialIds[(int)kind]) }, out draw);

    /// <summary>
    /// Takes in what loaded, writes the default rows of new material shaders, packs the rows that changed, and asks for
    /// the materials buffer.
    /// </summary>
    public bool Update(RenderGraph graph, out string? error)
    {
        while (_loaded.TryDequeue(out (ulong Id, Result<Material> Loaded) done))
        {
            _materials[done.Id] = done.Loaded.Ok ? done.Loaded.Value : null;
            if (!done.Loaded.Ok)
                _errors[done.Id] = done.Loaded.Error;
            _materialsLoading.Remove(done.Id);
        }

        while (_reflected.TryDequeue(out (ulong Shader, Result<ShaderInfo> Info) done))
        {
            _shaders[done.Shader] = done.Info.Ok ? done.Info.Value : ShaderInfo.Failed;
            if (!done.Info.Ok)
                _errors[done.Shader] = done.Info.Error;
        }

        while (_defaults.TryDequeue(out (ulong Shader, byte[]? Row) done))
        {
            ref ShaderInfo info = ref CollectionsMarshal.GetValueRefOrNullRef(_shaders, done.Shader);
            info = done.Row is null ? ShaderInfo.Failed : info with { Defaults = done.Row };
        }

        int pending = 0;
        foreach ((MaterialInstance instance, RowEntry row) in _rows)
        {
            if (!Pack(graph, instance, row))
                pending++;
        }

        Result<GpuBuffer> rows = _gpu.GetBuffer(
            new BufferDescription(
                "Materials",
                (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(_pool.Count, MinPoolBytes))
            )
        );
        if (!rows.Ok)
        {
            error = rows.Error;

            return false;
        }

        Rows = rows.Value;
        foreach ((MaterialInstance instance, RowEntry row) in _rows)
        {
            if (!row.IsSent && row.Offset != uint.MaxValue)
            {
                // The properties of the material asset are before the row of its struct.
                int start = (int)row.Offset - PropertiesBytes;
                ReadOnlySpan<byte> bytes = CollectionsMarshal.AsSpan(_pool).Slice(start, row.Size + PropertiesBytes);
                if (graph.Upload(Rows, bytes, (ulong)start))
                    CollectionsMarshal.GetValueRefOrNullRef(_rows, instance) = row with { IsSent = true };
            }
        }

        PendingCount = pending;
        error = null;

        return true;
    }

    private static int Align(int bytes) => (bytes + RowAlignment - 1) / RowAlignment * RowAlignment;

    /// <summary>
    /// The alpha mode of <paramref name="material"/>: its own, or the one of its transparency.
    /// </summary>
    private static AlphaMode GetAlphaMode(Material? material) =>
        material?.AlphaMode
        ?? material?.Transparency switch
        {
            Transparency.Masked => AlphaMode.Mask,
            Transparency.Transparent => AlphaMode.Blend,
            Transparency.Opaque or null => AlphaMode.Opaque,
            _ => AlphaMode.Opaque,
        };

    /// <summary>
    /// What the material asset says beyond its params, as the shader reads it before the row of the struct. A
    /// translucent material shader with no specular transmission of its own lets one less its alpha through.
    /// </summary>
    private static GpuMaterialProperties GetProperties(Material? material, AlphaMode alphaMode, bool isTranslucent)
    {
        MaterialTransmission transmission = material?.Transmission ?? new MaterialTransmission();
        float specular = transmission.Specular ?? (isTranslucent ? -1 : 0);

        return new GpuMaterialProperties
        {
            AlphaMode = (uint)alphaMode,
            AlphaCutoff = material?.AlphaCutoff ?? 0.5f,
            SpecularTransmission = specular,
            DiffuseTransmission = transmission.Diffuse,
            Thickness = transmission.Thickness,
            Ior = transmission.Ior,
            AttenuationDistance = transmission.AttenuationDistance ?? float.PositiveInfinity,
            AttenuationColor = new Vector4(
                transmission.AttenuationColor.R,
                transmission.AttenuationColor.G,
                transmission.AttenuationColor.B,
                transmission.AttenuationColor.A
            ),
        };
    }

    /// <summary>
    /// Bevy's render phase of a material (<c>MaterialProperties::render_phase_type</c> in
    /// <c>crates/bevy_pbr/src/material.rs</c>): a material that light goes through is transmissive, whatever its
    /// alpha mode; else a blend of any kind is transparent.
    /// </summary>
    private static BatchPhase GetPhase(AlphaMode alphaMode, bool isTransmissive) =>
        isTransmissive
            ? BatchPhase.Transmissive
            : alphaMode switch
            {
                AlphaMode.Blend or AlphaMode.Premultiplied or AlphaMode.Add or AlphaMode.Multiply =>
                    BatchPhase.Transparent,
                AlphaMode.Mask => BatchPhase.Masked,
                AlphaMode.Opaque => BatchPhase.Opaque,
                _ => BatchPhase.Opaque,
            };

    /// <summary>
    /// Packs the row of <paramref name="instance"/> when its material and shader are known and it changed.
    /// </summary>
    /// <returns>False while it loads.</returns>
    private bool Pack(RenderGraph graph, MaterialInstance instance, RowEntry row)
    {
        int failure = FailureMaterialIds.IndexOf(instance.Handle.Id);
        bool isLoading = false;
        Material? material = failure >= 0 ? null : GetMaterial(instance.Handle, out isLoading);
        if (failure < 0 && material is null)
        {
            if (isLoading)
                return false;

            // The material failed: it draws as the failure of a material, whose row is its own.
            return Point(instance, row, FailureKind.Material, instance.Handle.Id);
        }

        Handle<Shader> shader = material?.Shader ?? _forwardModule;
        ShaderInfo info = GetShader(shader, material is null ? Failure.Type : null);
        if (info.State == GpuState.Loading)
            return false;

        if (info.State == GpuState.Failed)
        {
            // A failure's own shader that failed leaves nothing to wait for: its meshes draw nothing.
            return failure >= 0 || Point(instance, row, FailureKind.MaterialShader, shader.Id);
        }

        if (info.Defaults is null)
        {
            WriteDefaults(graph, shader, info);

            return false;
        }

        long version = material?.Params.Version ?? 0;
        if (row.Offset != uint.MaxValue && row.Version == version && !row.IsWaiting)
            return true;

        int size = Align(info.Defaults.Length);
        uint offset =
            row.Offset != uint.MaxValue && row.Size == size
                ? row.Offset
                : (uint)(Allocate(size + PropertiesBytes) + PropertiesBytes);
        Span<byte> bytes = CollectionsMarshal.AsSpan(_pool).Slice((int)offset, size);
        info.Defaults.CopyTo(bytes);
        GpuPacked packed = new(GpuState.Ready, 0, null);
        if (material is not null)
        {
            packed = GpuPacker.Pack(
                info.Fields,
                new MaterialParams(material, instance.Overrides, _textures.Get),
                MemoryMarshal.Cast<byte, uint>(bytes)
            );
        }
        else
        {
            Span<float> color = MemoryMarshal.Cast<byte, float>(bytes);
            FailureColors.Slice(failure * 3, 3).CopyTo(color);
        }

        AlphaMode alphaMode = GetAlphaMode(material);
        GpuMaterialProperties properties = GetProperties(material, alphaMode, info.IsTranslucent);
        MemoryMarshal.Write(CollectionsMarshal.AsSpan(_pool)[((int)offset - PropertiesBytes)..], in properties);
        BatchPhase phase = GetPhase(alphaMode, properties.SpecularTransmission != 0);
        InstanceFlags flags = (InstanceFlags)((uint)alphaMode << (int)InstanceFlags.AlphaModeShift);
        if (phase is BatchPhase.Opaque or BatchPhase.Masked)
            flags |= InstanceFlags.InPrepass;
        if (info.IsPorous)
            flags |= InstanceFlags.PorousToSky;
        uint failed = 0;
        if (packed.Misfit is { } misfit)
            failed = _failures.Get(FailureKind.Param, misfit, $"the param does not fit {info.Type.Type}.");
        else if (packed.FailedTexture != 0)
            failed = _failures.Get(FailureKind.Texture, GetName(packed.FailedTexture), "the texture did not load.");

        bool castsShadows = material?.CastsShadows ?? phase is BatchPhase.Opaque or BatchPhase.Masked;
        MaterialDraw draw = new(
            info.Type,
            phase,
            alphaMode,
            material?.IsDoubleSided ?? false,
            castsShadows,
            offset,
            flags,
            failed
        );
        if (draw != row.Draw)
            Version++;

        CollectionsMarshal.GetValueRefOrNullRef(_rows, instance) = new RowEntry(
            offset,
            size,
            packed.State == GpuState.Loading ? -1 : version,
            draw,
            false
        );

        return packed.State != GpuState.Loading;
    }

    /// <summary>
    /// Points the row of <paramref name="instance"/> at the row of a failure, once that row is packed.
    /// </summary>
    private bool Point(MaterialInstance instance, RowEntry row, FailureKind kind, ulong failed)
    {
        if (!TryGetFailure(kind, out MaterialDraw draw))
            return false;

        string why = _errors.GetValueOrDefault(failed, "it did not load.");
        draw = draw with { Failure = _failures.Get(kind, GetName(failed), why) };
        if (row.Draw != draw)
        {
            CollectionsMarshal.GetValueRefOrNullRef(_rows, instance) = new RowEntry(draw.Row, 0, 0, draw, true);
            Version++;
        }

        return true;
    }

    /// <summary>
    /// The path of the asset with <paramref name="id"/>, or its id where it has no file.
    /// </summary>
    private string GetName(ulong id) =>
        _assets.GetPath(new Handle<Material>(id)) ?? id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The material, or null while it loads or when it failed, as <paramref name="isLoading"/> tells.
    /// </summary>
    private Material? GetMaterial(Handle<Material> handle, out bool isLoading)
    {
        isLoading = false;
        if (_materials.TryGetValue(handle.Id, out Material? material))
            return material;

        isLoading = true;
        if (_materialsLoading.Add(handle.Id))
            LoadAsync(handle).FireAndForget();

        return null;
    }

    private ShaderInfo GetShader(Handle<Shader> shader, string? type)
    {
        if (_shaders.TryGetValue(shader.Id, out ShaderInfo info))
            return info;

        string name = type ?? Path.GetFileNameWithoutExtension(_assets.GetPath(shader) ?? string.Empty);
        info = ShaderInfo.Loading;
        _shaders[shader.Id] = info;
        ReflectAsync(new ShaderTypeArgument(shader, name)).FireAndForget();

        return info;
    }

    /// <summary>
    /// Records the pass that writes the default row of <paramref name="shader"/> into a buffer that the CPU reads back.
    /// </summary>
    private void WriteDefaults(RenderGraph graph, Handle<Shader> shader, in ShaderInfo info)
    {
        ShaderEntry entry = new()
        {
            Module = _defaultsModule,
            Name = "WriteMaterialDefaults",
            Stage = ShaderStage.Compute,
            TypeArguments = [info.Type],
        };
        Result<GpuBuffer> row = _gpu.GetBuffer(
            new BufferDescription(
                $"Material defaults {shader.Id}",
                Align(info.Size),
                BufferUsages.Storage | BufferUsages.Readback
            )
        );
        GpuState state = _gpu.GetState(entry);
        if (state == GpuState.Failed || !row.Ok)
        {
            _defaults.Enqueue((shader.Id, null));

            return;
        }

        if (state == GpuState.Loading || !_defaultsAsked.Add(shader.Id))
            return;

        graph
            .Compute("Material defaults", entry, new GpuConstants(row.Value.Id), RenderStage.Prepare)
            .Writes(row.Value)
            .Dispatch(1);
        graph.ReadBack(row.Value, RenderStage.Prepare);
        ReadDefaultsAsync(shader.Id, row.Value, info.Size).FireAndForget();
    }

    private int Allocate(int size)
    {
        int offset = _pool.Count;
        CollectionsMarshal.SetCount(_pool, offset + size);

        return offset;
    }

    private async Task LoadAsync(Handle<Material> material) =>
        _loaded.Enqueue(
            (material.Id, await _assets.LoadAsync(material, null, CancellationToken.None).ConfigureAwait(false))
        );

    private async Task ReflectAsync(ShaderTypeArgument type)
    {
        Result<ImmutableArray<ShaderField>> fields = await _compiler
            .ReflectAsync(type, CancellationToken.None)
            .ConfigureAwait(false);
        if (!fields.Ok)
        {
            _reflected.Enqueue((type.Module.Id, Result.Failure(fields.Error)));

            return;
        }

        int size = 0;
        foreach (ShaderField field in fields.Value)
        {
            size = Math.Max(size, (int)(field.Offset + field.Size));
        }

        // The material contract's translucent shader, as Glass, declares Translucent = 1. One that declares none is not.
        Result<long> translucent = await _compiler
            .ReflectConstantAsync(type, "Translucent", CancellationToken.None)
            .ConfigureAwait(false);
        bool isTranslucent = translucent.Ok && translucent.Value != 0;

        // A shader whose light goes through gaps, as Foliage, declares Porous = 1: the sky's occlusion fades through it.
        Result<long> porous = await _compiler
            .ReflectConstantAsync(type, "Porous", CancellationToken.None)
            .ConfigureAwait(false);
        bool isPorous = porous.Ok && porous.Value != 0;

        // The effect contract of the struct tells where the effect holds; a point effect is the default.
        Result<bool> pixelEffect = await _compiler
            .ReflectConformsAsync(type, "IPixelEffect", CancellationToken.None)
            .ConfigureAwait(false);
        Result<bool> cameraEffect = await _compiler
            .ReflectConformsAsync(type, "ICameraEffect", CancellationToken.None)
            .ConfigureAwait(false);
        EffectKind effect =
            pixelEffect.Ok && pixelEffect.Value ? EffectKind.Pixel
            : cameraEffect.Ok && cameraEffect.Value ? EffectKind.Camera
            : EffectKind.Point;
        _reflected.Enqueue(
            (
                type.Module.Id,
                Result.Success(
                    new ShaderInfo(GpuState.Ready, type, fields.Value, size, isTranslucent, isPorous, effect, null)
                )
            )
        );
    }

    private async Task ReadDefaultsAsync(ulong shader, GpuBuffer buffer, int size)
    {
        Result<ReadOnlyMemory<byte>> read = await _gpu.ReadBackAsync(buffer, 0, size, CancellationToken.None)
            .ConfigureAwait(false);
        _defaults.Enqueue((shader, read.Ok ? read.Value.ToArray() : null));
    }

    /// <summary>
    /// A material shader: its struct, its fields, the bytes of its struct, whether it declares itself translucent or
    /// porous, which kind of effect it is when an effect, and its default row once read back.
    /// </summary>
    private readonly record struct ShaderInfo(
        GpuState State,
        ShaderTypeArgument Type,
        ImmutableArray<ShaderField> Fields,
        int Size,
        bool IsTranslucent,
        bool IsPorous,
        EffectKind Effect,
        byte[]? Defaults
    )
    {
        public static ShaderInfo Loading => new(GpuState.Loading, default, [], 0, false, false, EffectKind.Point, null);

        public static ShaderInfo Failed => new(GpuState.Failed, default, [], 0, false, false, EffectKind.Point, null);
    }

    /// <summary>
    /// A material's row: its byte offset in the pool, or none yet; its size; the version of the material's params it
    /// holds, or -1 while a texture loads; what draws it; and whether its bytes are on the GPU.
    /// </summary>
    private readonly record struct RowEntry(uint Offset, int Size, long Version, MaterialDraw Draw, bool IsSent)
    {
        public bool IsWaiting => Version < 0;
    }
}

/// <summary>
/// Where an effect material of a <see cref="PostProcessing"/> holds, which the effect contract of its
/// shader tells.
/// </summary>
public enum EffectKind : byte
{
    /// <summary>
    /// At each point of the world (<c>IPointEffect</c>): a shader reads its params at the point that it shades.
    /// </summary>
    Point,

    /// <summary>
    /// On the picture of a view, by the weight at the camera (<c>IPixelEffect</c>): a pass runs its code.
    /// </summary>
    Pixel,

    /// <summary>
    /// At the camera of a view (<c>ICameraEffect</c>): a gem reads its params.
    /// </summary>
    Camera,
}

/// <summary>
/// The twin of <c>MaterialProperties</c> in <c>ForwardRendering/MaterialSurface.slang</c>: the alpha mode, the cutoff
/// and the transmission of a material asset.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuMaterialProperties
{
    public uint AlphaMode;
    public float AlphaCutoff;

    /// <summary>
    /// Below 0: one less the surface's alpha.
    /// </summary>
    public float SpecularTransmission;

    public float DiffuseTransmission;
    public float Thickness;
    public float Ior;
    public float AttenuationDistance;
    public uint Pad;
    public Vector4 AttenuationColor;
}
