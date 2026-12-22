using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Ecs.Components;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Graphics.Gpu;

/// <summary>
/// The materials on the GPU: each material shader's fields and default row, and a row for each material with the
/// params of its slot.
/// </summary>
/// <remarks>
/// A material loads on a worker at the first ask, through a <see cref="GpuResourceCache{TSource, T}"/>, and its
/// shader's fields are reflected and its default row is read back from the GPU once. A row is packed again when its
/// params change or one of its textures comes. A material that failed draws as a failure. A row that nothing asked for
/// in <see cref="Resources.AssetUnusedSec"/> seconds unloads: its bytes are free for the next row, and its textures
/// are asked for no more. Each row asks for its material in each frame, so a material unloads when no row asks for it.
/// Render thread.
/// </remarks>
public sealed class GpuMaterials : IGpuUpload<Material, GpuMaterials.LoadedMaterial>
{
    private const int MinPoolBytes = 1 << 16;

    private const int RowAlignment = 16;

    private readonly Assets _assets;

    private readonly Resources _gpu;

    private readonly IShaderCompiler _compiler;

    private readonly GpuTextures _textures;

    private readonly GpuFailures _failures;

    /// <summary>
    /// Why each material shader that failed did, by its id.
    /// </summary>
    private readonly Dictionary<ulong, string> _shaderErrors = [];

    // The module of the failures' material shader, which a mesh draws with in place of a material that failed.
    private readonly AssetHandle<Shader> _failureModule;

    // The struct of the failures' material shader.
    private readonly ShaderTypeArgument _failure;

    private readonly Dictionary<ulong, ShaderInfo> _shaders = [];

    private readonly GpuResourceCache<Material, LoadedMaterial> _materials;

    private readonly Dictionary<MaterialInstance, RowEntry> _rows = [];

    private readonly ConcurrentQueue<(ulong Shader, int Generation, Result<ShaderInfo> Info)> _reflected = new();

    private readonly ConcurrentQueue<(ulong Shader, int Generation, byte[]? Row)> _defaults = new();

    private readonly List<byte> _pool = [];

    // The ranges of the pool that rows have.
    private readonly RangeAllocator _poolRanges = new();

    // The texture params that the row that is packed now asked for.
    private readonly List<MaterialParam> _packedTextures = [];

    // The time of the last call of Update, as RenderFrame.AppSec: the time of each ask until the next call.
    private double _nowSec;

    // Counts the reloads of the shaders: a reflection or a default row that a reload made old is dropped as it lands.
    private int _shaderGeneration;

    private readonly HashSet<ulong> _defaultsAsked = [];

    /// <summary>
    /// The shaders whose default row a caller asked for with <see cref="GetDefaultParams"/>, by id.
    /// </summary>
    private readonly Dictionary<ulong, AssetHandle<Shader>> _defaultsWanted = [];

    private readonly AssetHandle<Shader> _defaultsModule;

    internal GpuMaterials(
        Assets assets,
        Resources gpu,
        IShaderCompiler compiler,
        GpuTextures textures,
        GpuFailures failures
    )
    {
        _assets = assets;
        _failures = failures;
        _gpu = gpu;
        _compiler = compiler;
        _textures = textures;
        _materials = new GpuResourceCache<Material, LoadedMaterial>(this);
        _failureModule = assets.Find<Shader>("Magic/Shaders/Material/Failure.slang");
        _defaultsModule = assets.Find<Shader>("Magic/Shaders/Material/Materials.slang");
        _failure = new ShaderTypeArgument(_failureModule, "FailureSurface");
        // The failures' rows are there from the start, so packing a material that failed adds none.
        foreach (ulong id in FailureMaterialIds)
        {
            _rows[new MaterialInstance { Handle = new AssetHandle<Material>(id) }] = RowEntry.None;
        }
    }

    internal GpuBuffer Rows { get; private set; }

    /// <summary>
    /// Counts the changes of a <see cref="GpuMaterial"/>: its shader, its row or its flags.
    /// </summary>
    internal int Version { get; private set; }

    /// <summary>
    /// How many materials and material shaders load.
    /// </summary>
    internal int PendingCount { get; private set; }

    /// <summary>
    /// The bytes of the <see cref="GpuMaterialProperties"/> before each row. The twin of
    /// <c>MATERIAL_PROPERTIES_BYTES</c> in <c>Surface/MaterialSurface.slang</c>, which takes the size of the Slang twin.
    /// </summary>
    private static int PropertiesBytes => Unsafe.SizeOf<GpuMaterialProperties>();

    /// <summary>
    /// The ids under which the failures' rows are kept: no material asset has them.
    /// </summary>
    private static ReadOnlySpan<ulong> FailureMaterialIds => [ulong.MaxValue - 2, ulong.MaxValue - 1, ulong.MaxValue];

    /// <summary>
    /// The colours of the solid failures, as the debugging doc names them.
    /// </summary>
    private static ReadOnlySpan<float> FailureColors => [0, 0.5f, 0.5f, 1, 0, 1, 0.5f, 0, 1];

    /// <summary>
    /// The module of the shader of <paramref name="effect"/>, and the params of its struct as packed, or false while
    /// it loads and when it failed; the first ask starts to load it.
    /// </summary>
    /// <remarks>
    /// The bytes hold until the next <see cref="Update"/>.
    /// </remarks>
    public bool TryGetParams(MaterialInstance effect, out ShaderTypeArgument shader, out ReadOnlySpan<byte> bytes)
    {
        shader = default;
        bytes = default;
        // A row of no size points at the row of a failure.
        if (!TryGet(effect, out GpuMaterial material) || _rows[effect].Size == 0)
            return false;

        shader = material.Type;
        bytes = CollectionsMarshal.AsSpan(_pool).Slice((int)material.Row, _rows[effect].Size);

        return true;
    }

    /// <summary>
    /// The default row of the material shader <paramref name="shader"/>: the params of its struct as its initializers
    /// give them, which a material that leaves a param out takes. The first ask loads the shader and reads the row on
    /// the GPU.
    /// </summary>
    /// <param name="shader">The module of the shader.</param>
    /// <param name="bytes">The row, packed as <see cref="TryGetParams"/> packs a row. It holds until the next <see cref="Update"/>.</param>
    /// <returns><see cref="GpuState.Ready"/> when <paramref name="bytes"/> holds the row, <see cref="GpuState.Loading"/> while it is read, or <see cref="GpuState.Failed"/>.</returns>
    public GpuState GetDefaultParams(AssetHandle<Shader> shader, out ReadOnlySpan<byte> bytes)
    {
        ShaderInfo info = GetShader(shader, null);
        _defaultsWanted[shader.Id] = shader;
        bytes = info.State == GpuState.Ready && info.Defaults is not null ? info.Defaults : default;

        return info.State == GpuState.Ready && info.Defaults is null ? GpuState.Loading : info.State;
    }

    /// <summary>
    /// Takes in what loaded, unloads each row that nothing asked for since <paramref name="keepSinceSec"/>, writes the
    /// default rows of new material shaders, packs the rows that changed, and asks for the materials buffer. The
    /// frame's <see cref="RenderFrame.AppSec"/> is the time of its asks.
    /// </summary>
    internal void Update(in RenderFrame frame, RenderGraph graph, double keepSinceSec)
    {
        _nowSec = frame.AppSec;
        _materials.Update(frame, keepSinceSec);
        while (_reflected.TryDequeue(out (ulong Shader, int Generation, Result<ShaderInfo> Info) done))
        {
            if (done.Generation != _shaderGeneration)
                continue;

            _shaders[done.Shader] = done.Info.Ok ? done.Info.Value : ShaderInfo.Failed;
            if (!done.Info.Ok)
                _shaderErrors[done.Shader] = done.Info.Error;
        }

        while (_defaults.TryDequeue(out (ulong Shader, int Generation, byte[]? Row) done))
        {
            if (done.Generation != _shaderGeneration)
                continue;

            ref ShaderInfo info = ref CollectionsMarshal.GetValueRefOrNullRef(_shaders, done.Shader);
            info = done.Row is null ? ShaderInfo.Failed : info with { Defaults = done.Row };
        }

        foreach ((ulong id, AssetHandle<Shader> wanted) in _defaultsWanted)
        {
            if (
                _shaders.TryGetValue(id, out ShaderInfo found)
                && found.State == GpuState.Ready
                && found.Defaults is null
            )
                WriteDefaults(graph, wanted, found);
        }

        UnloadUnused(keepSinceSec);
        int pending = 0;
        foreach ((MaterialInstance instance, RowEntry row) in _rows)
        {
            if (!Pack(graph, instance, row))
                pending++;
        }

        Rows = _gpu.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(Resources.Buffers.Materials, _pool.Count, minBytes: MinPoolBytes)
        );
        if (frame.LacksResource)
            return;

        _gpu.ReportUse(Rows, _poolRanges.UsedCount);
        foreach ((MaterialInstance instance, RowEntry row) in _rows)
        {
            if (!row.IsSent && row.Offset != uint.MaxValue)
            {
                // The properties of the material asset are before the row of its struct.
                int start = (int)row.Offset - PropertiesBytes;
                ReadOnlySpan<byte> bytes = CollectionsMarshal.AsSpan(_pool).Slice(start, row.Size + PropertiesBytes);
                if (_gpu.Upload(Rows, bytes, (ulong)start))
                    CollectionsMarshal.GetValueRefOrNullRef(_rows, instance) = row with { IsSent = true };
            }
        }

        PendingCount = pending;
    }

    /// <summary>
    /// Loads the material with <paramref name="id"/> again, as its file changed. Its rows keep what they hold until it
    /// has loaded, then they are packed again.
    /// </summary>
    internal void Invalidate(ulong id) => _materials.Invalidate(id);

    /// <summary>
    /// Reflects each material shader again, as a shader file changed. Each row keeps what it holds until the new
    /// default row of its shader is read, then it is packed again.
    /// </summary>
    internal void ReloadShaders()
    {
        _shaderGeneration++;
        _shaders.Clear();
        _shaderErrors.Clear();
        _defaultsAsked.Clear();
    }

    /// <summary>
    /// The material of <paramref name="instance"/> on the GPU, or false while it or one of its textures loads; the
    /// first ask starts to load it.
    /// </summary>
    /// <remarks>
    /// Ask in each frame that draws with the material, so that its row stays on the GPU. A row that waits for a
    /// texture holds no texture there, so nothing draws with it: what is drawn one time and kept, such as the
    /// picture of a proxy, would keep the material without its texture.
    /// </remarks>
    internal bool TryGet(MaterialInstance instance, out GpuMaterial material)
    {
        ref RowEntry row = ref CollectionsMarshal.GetValueRefOrAddDefault(_rows, instance, out bool exists);
        if (!exists)
            row = RowEntry.None;

        // An ask for the row is an ask for its textures, so that they stay on the GPU as long as it does.
        row = row with
        {
            AskedSec = _nowSec,
        };
        foreach (MaterialParam param in row.Textures)
        {
            _textures.Get(param, out _, out _);
        }

        material = row.Material;

        return row.Offset != uint.MaxValue && !row.IsWaiting;
    }

    /// <summary>
    /// The row of a solid failure of <paramref name="kind"/>.
    /// </summary>
    internal bool TryGetFailure(FailureKind kind, out GpuMaterial material) =>
        TryGet(
            new MaterialInstance { Handle = new AssetHandle<Material>(FailureMaterialIds[(int)kind]) },
            out material
        );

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

        AssetHandle<Shader> shader = material?.Shader ?? _failureModule;
        ShaderInfo info = GetShader(shader, material is null ? _failure.Type : null);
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

        // A material or a default row that loaded again, or a texture that changed on the GPU, packs the row again.
        long version = material?.Params.Version ?? 0;
        bool isPacked =
            row.Offset != uint.MaxValue
            && row.Version == version
            && ReferenceEquals(row.Source, material)
            && ReferenceEquals(row.Defaults, info.Defaults)
            && row.TexturesReplaced == _textures.Replaced;
        if (isPacked && !row.IsWaiting)
            return true;

        // A row that waits for a texture is packed again only when a texture came or failed.
        if (isPacked && row.TexturesVersion == _textures.Version)
            return false;

        int size = Align(info.Defaults.Length);
        uint offset = row.Offset;
        if (row.Offset == uint.MaxValue || row.Size != size)
        {
            Free(row);
            offset = (uint)(Allocate(size + PropertiesBytes) + PropertiesBytes);
        }

        Span<byte> bytes = CollectionsMarshal.AsSpan(_pool).Slice((int)offset, size);
        info.Defaults.CopyTo(bytes);
        (GpuState State, ulong FailedTexture, string? Misfit) packed = (GpuState.Ready, 0, null);
        _packedTextures.Clear();
        if (material is not null)
            packed = PackParams(info.Fields, material, instance.Overrides, MemoryMarshal.Cast<byte, uint>(bytes));
        else
        {
            Span<float> color = MemoryMarshal.Cast<byte, float>(bytes);
            FailureColors.Slice(failure * 3, 3).CopyTo(color);
        }

        AlphaMode alphaMode = GetAlphaMode(material);
        GpuMaterialProperties properties = GetProperties(material, alphaMode, info.IsTranslucent);
        MemoryMarshal.Write(CollectionsMarshal.AsSpan(_pool)[((int)offset - PropertiesBytes)..], in properties);
        BatchPhase phase = GetPhase(alphaMode, properties.SpecularTransmission != 0);
        InstanceBits flags = info.IsPorous ? InstanceBits.Porous : InstanceBits.None;
        uint failed = 0;
        if (packed.Misfit is { } misfit)
            failed = _failures.Get(FailureKind.Param, misfit, $"the param does not fit {info.Type.Type}.");
        else if (packed.FailedTexture != 0)
            failed = _failures.Get(FailureKind.Texture, GetName(packed.FailedTexture), "the texture did not load.");

        bool castsShadows = material?.CastsShadows ?? phase is BatchPhase.Opaque or BatchPhase.Masked;
        GpuMaterial gpuMaterial = new(
            info.Type,
            phase,
            alphaMode,
            material?.IsDoubleSided ?? false,
            castsShadows,
            offset,
            flags,
            failed
        );
        // The version also changes when the last texture of the row arrives, so that its instances are made then.
        bool isWaiting = packed.State == GpuState.Loading;
        if (gpuMaterial != row.Material || isWaiting != row.IsWaiting)
            Version++;

        CollectionsMarshal.GetValueRefOrNullRef(_rows, instance) = new RowEntry(
            offset,
            size,
            version,
            isWaiting,
            _textures.Version,
            gpuMaterial,
            false,
            [.. _packedTextures],
            row.AskedSec,
            material,
            info.Defaults,
            _textures.Replaced
        );

        return !isWaiting;
    }

    /// <summary>
    /// Points the row of <paramref name="instance"/> at the row of a failure, once that row is packed.
    /// </summary>
    private bool Point(MaterialInstance instance, RowEntry row, FailureKind kind, ulong failed)
    {
        if (!TryGetFailure(kind, out GpuMaterial material))
            return false;

        string why =
            (kind == FailureKind.Material ? _materials.GetError(failed) : _shaderErrors.GetValueOrDefault(failed))
            ?? "it did not load.";
        material = material with { Failure = _failures.Get(kind, GetName(failed), why) };
        if (row.Material != material)
        {
            Free(row);
            CollectionsMarshal.GetValueRefOrNullRef(_rows, instance) = new RowEntry(
                material.Row,
                0,
                0,
                false,
                0,
                material,
                true,
                [],
                row.AskedSec,
                null,
                null,
                0
            );
            Version++;
        }

        return true;
    }

    /// <summary>
    /// The path of the asset with <paramref name="id"/>, or its id where it has no file.
    /// </summary>
    private string GetName(ulong id) =>
        _assets.GetPath(new AssetHandle<Material>(id))
        ?? id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The material, or null while it loads or when it failed, as <paramref name="isLoading"/> tells.
    /// </summary>
    private Material? GetMaterial(AssetHandle<Material> handle, out bool isLoading)
    {
        GpuResource<LoadedMaterial> material = _materials.Get(handle.Id);
        isLoading = material.State == GpuState.Loading;

        return material.State == GpuState.Ready ? material.Value.Material : null;
    }

    private ShaderInfo GetShader(AssetHandle<Shader> shader, string? type)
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
    private void WriteDefaults(RenderGraph graph, AssetHandle<Shader> shader, in ShaderInfo info)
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
                new ResourceHandle<GpuBuffer>($"Material defaults {shader.Id}"),
                Align(info.Size),
                BufferUsages.Storage | BufferUsages.Readback
            )
        );
        GpuState state = _gpu.GetState(entry);
        if (state == GpuState.Failed || !row.Ok)
        {
            _defaults.Enqueue((shader.Id, _shaderGeneration, null));

            return;
        }

        if (state == GpuState.Loading || !_defaultsAsked.Add(shader.Id))
            return;

        graph
            .Compute("Material defaults", entry, new GpuConstants(row.Value.Id), RenderStage.Prepare)
            .Writes(row.Value)
            .Dispatch(1);
        graph.ReadBack(row.Value, RenderStage.Prepare);
        ReadDefaultsAsync(shader.Id, _shaderGeneration, row.Value, info.Size).FireAndForget();
    }

    /// <summary>
    /// Gets a range of the pool for a row. Its bytes are what a row before it left, so the caller writes all of them.
    /// </summary>
    private int Allocate(int size)
    {
        int offset = _poolRanges.Allocate(size);
        if (_pool.Count < _poolRanges.End)
            CollectionsMarshal.SetCount(_pool, _poolRanges.End);

        return offset;
    }

    /// <summary>
    /// Gives the bytes of <paramref name="row"/> back to the pool. A row that points at the row of a failure has none.
    /// </summary>
    private void Free(in RowEntry row)
    {
        if (row.Size > 0)
            _poolRanges.Free((int)row.Offset - PropertiesBytes, row.Size + PropertiesBytes);
    }

    /// <summary>
    /// Unloads each row that nothing asked for since <paramref name="keepSinceSec"/>. The rows of the failures stay.
    /// </summary>
    private void UnloadUnused(double keepSinceSec)
    {
        bool isRemoved = false;
        // A dictionary lets its loop remove the entry that it is at.
        foreach ((MaterialInstance instance, RowEntry row) in _rows)
        {
            if (FailureMaterialIds.Contains(instance.Handle.Id) || row.AskedSec >= keepSinceSec)
                continue;

            _rows.Remove(instance);
            Free(row);
            isRemoved = true;
        }

        if (isRemoved)
            CollectionsMarshal.SetCount(_pool, _poolRanges.End);
    }

    /// <summary>
    /// Packs the params of a slot, over those of its material, into <paramref name="words"/>, each into the field of
    /// <paramref name="fields"/> that it names. It notes each texture param that the row asks for.
    /// </summary>
    /// <remarks>
    /// A texture's heap id goes into its <c>TextureRef</c> field, and its sampler's into the <c>SamplerRef</c> field
    /// named for it with "Sampler" after. A texture given to a field that is no texture, or numbers to one that is,
    /// fits nothing and leaves the field as it was. A field that no param sets stays as it was.
    /// </remarks>
    /// <returns>
    /// Loading while a texture loads, the id of the first texture that failed, which packs as none, and the first
    /// field that no param fits.
    /// </returns>
    private (GpuState State, ulong FailedTexture, string? Misfit) PackParams(
        ImmutableArray<ShaderField> fields,
        Material material,
        MaterialOverrides overrides,
        Span<uint> words
    )
    {
        GpuState state = GpuState.Ready;
        ulong failedTexture = 0;
        string? misfit = null;
        foreach (ShaderField field in fields)
        {
            if (
                !overrides.TryGet(field.Name, out MaterialParam? param)
                && !material.Params.TryGetValue(field.Name, out param)
            )
                continue;

            bool isTexture = field.Struct == "TextureRef";
            bool isColor = param.R != 0 || param.G != 0 || param.B != 0 || param.A != 0;
            bool hasNumbers = param.X != 0 || param.Y != 0 || param.Z != 0 || param.W != 0 || isColor;
            ulong texture =
                param.RenderTexture != AssetHandle<RenderTexture>.None ? param.RenderTexture.Id : param.Texture.Id;
            if (isTexture ? texture == 0 && hasNumbers : texture != 0)
            {
                misfit ??= field.Name;

                continue;
            }

            if (isTexture)
            {
                if (texture == 0)
                    continue;

                // The texture's heap id goes into its field, and its sampler's into the SamplerRef field named for it.
                _packedTextures.Add(param);
                GpuState got = _textures.Get(param, out uint id, out uint sampler);
                foreach (ShaderField other in fields)
                {
                    if (other.Name == field.Name)
                        words[(int)other.Offset / 4] = id;
                    else if (other.Struct == "SamplerRef" && IsSamplerOf(other.Name, field.Name))
                        words[(int)other.Offset / 4] = sampler;
                }

                if (got == GpuState.Failed && failedTexture == 0)
                    failedTexture = texture;
                else if (got == GpuState.Loading)
                    state = GpuState.Loading;

                continue;
            }

            // A param that sets a colour fills the field from its RGBA, and one that sets no colour from its XYZW.
            Span<uint> into = words.Slice((int)field.Offset / 4, (int)field.Size / 4);
            ReadOnlySpan<float> values = isColor
                ? [param.R, param.G, param.B, param.A]
                : [param.X, param.Y, param.Z, param.W];
            for (int i = 0; i < into.Length && i < values.Length; i++)
            {
                into[i] = BitConverter.SingleToUInt32Bits(values[i]);
            }
        }

        return (state, failedTexture, misfit);

        static bool IsSamplerOf(string field, string texture) =>
            field.Length == texture.Length + "Sampler".Length
            && field.StartsWith(texture, StringComparison.Ordinal)
            && field.EndsWith("Sampler", StringComparison.Ordinal);
    }

    Task<Result<Material>> IGpuUpload<Material, LoadedMaterial>.LoadAsync(ulong id, CancellationToken cancel) =>
        _assets.LoadAsync(new AssetHandle<Material>(id), null, cancel);

    /// <summary>
    /// Takes the material as it is: what goes on the GPU is the row of each of its instances.
    /// </summary>
    GpuResource<LoadedMaterial> IGpuUpload<Material, LoadedMaterial>.Upload(
        in RenderFrame frame,
        ulong id,
        Material source
    ) => new(GpuState.Ready, new LoadedMaterial(source));

    GpuResource<LoadedMaterial> IGpuUpload<Material, LoadedMaterial>.Keep(
        in RenderFrame frame,
        ulong id,
        LoadedMaterial value
    ) => new(GpuState.Ready, value);

    /// <summary>
    /// Does nothing: the rows of the material's instances unload on their own.
    /// </summary>
    void IGpuUpload<Material, LoadedMaterial>.Free(ulong id, LoadedMaterial value) { }

    private async Task ReflectAsync(ShaderTypeArgument type)
    {
        int generation = _shaderGeneration;
        Result<ImmutableArray<ShaderField>> fields = await _compiler
            .ReflectAsync(type, CancellationToken.None)
            .ConfigureAwait(false);
        if (!fields.Ok)
        {
            _reflected.Enqueue((type.Module.Id, generation, Result.Failure(fields.Error)));

            return;
        }

        int size = 0;
        foreach (ShaderField field in fields.Value)
        {
            size = Math.Max(size, (int)(field.Offset + field.Size));
        }

        // The material contract's translucent shader, as Glass, declares Translucent = 1. One that declares none is
        // not.
        Result<long> translucent = await _compiler
            .ReflectConstantAsync(type, "Translucent", CancellationToken.None)
            .ConfigureAwait(false);
        bool isTranslucent = translucent.Ok && translucent.Value != 0;

        // A shader whose light goes through gaps, as Foliage, declares Porous = 1.
        Result<long> porous = await _compiler
            .ReflectConstantAsync(type, "Porous", CancellationToken.None)
            .ConfigureAwait(false);
        bool isPorous = porous.Ok && porous.Value != 0;

        _reflected.Enqueue(
            (
                type.Module.Id,
                generation,
                Result.Success(new ShaderInfo(GpuState.Ready, type, fields.Value, size, isTranslucent, isPorous, null))
            )
        );
    }

    private async Task ReadDefaultsAsync(ulong shader, int generation, GpuBuffer buffer, int size)
    {
        Result<ReadOnlyMemory<byte>> read = await _gpu.ReadBackAsync(buffer, 0, size, CancellationToken.None)
            .ConfigureAwait(false);
        _defaults.Enqueue((shader, generation, read.Ok ? read.Value.ToArray() : null));
    }

    /// <summary>
    /// A material asset that loaded.
    /// </summary>
    internal readonly record struct LoadedMaterial(Material Material);

    /// <summary>
    /// A material shader: its struct, its fields, the bytes of its struct, whether it declares itself translucent or
    /// porous, and its default row once read back.
    /// </summary>
    private readonly record struct ShaderInfo(
        GpuState State,
        ShaderTypeArgument Type,
        ImmutableArray<ShaderField> Fields,
        int Size,
        bool IsTranslucent,
        bool IsPorous,
        byte[]? Defaults
    )
    {
        public static ShaderInfo Loading => new(GpuState.Loading, default, [], 0, false, false, null);

        public static ShaderInfo Failed => new(GpuState.Failed, default, [], 0, false, false, null);
    }

    /// <summary>
    /// A material's row: its byte offset in the pool, or none yet; its size, or 0 when it has no bytes of its own; the
    /// version of the material's params it holds, or -1 before it is packed; whether it waits for a texture, and the
    /// <see cref="GpuTextures.Version"/> it was packed at; its <see cref="GpuMaterial"/>; whether its bytes are on the
    /// GPU; the texture params that it asks for; the time of the frame that last asked for it; and the material, the
    /// default row of its shader and the <see cref="GpuTextures.Replaced"/> that it was packed from.
    /// </summary>
    private readonly record struct RowEntry(
        uint Offset,
        int Size,
        long Version,
        bool IsWaiting,
        int TexturesVersion,
        GpuMaterial Material,
        bool IsSent,
        ImmutableArray<MaterialParam> Textures,
        double AskedSec,
        Material? Source,
        byte[]? Defaults,
        int TexturesReplaced
    )
    {
        /// <summary>
        /// A row that is not packed yet.
        /// </summary>
        public static RowEntry None => new(uint.MaxValue, 0, -1, false, 0, default, false, [], 0, null, null, 0);
    }
}
