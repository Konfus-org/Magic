using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Ecs.Components;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Utils;

namespace Magic.Graphics.Gpu;

/// <summary>
/// The materials on the GPU: each material shader's fields and default row, and a row for each material with the
/// params of its slot.
/// </summary>
/// <remarks>
/// A material and its shader each load on a worker at the first ask, through a
/// <see cref="GpuResourceCache{TSource, T}"/> each: the shader's fields are reflected, and its default row is read
/// back from the GPU. A row is packed again when its material, its shader or one of its textures changes. A material
/// that failed draws as a failure. A row that nothing asked for
/// in <see cref="GpuResources.AssetUnusedSec"/> seconds unloads: its bytes are free for the next row, and its textures
/// are asked for no more. Each row asks for its material in each frame, so a material unloads when no row asks for it.
/// Render thread.
/// </remarks>
public sealed class GpuMaterials
    : IGpuUpload<Material, Material>,
        IGpuUpload<GpuMaterials.MaterialShader, GpuMaterials.MaterialShader>
{
    private const int MinPoolBytes = 1 << 16;

    private const int RowAlignment = 16;

    // The transmission of a material that sets none. Each row reads it in each frame, so it is made one time.
    private static readonly MaterialTransmission _noTransmission = new();

    private readonly Assets _assets;

    private readonly GpuResources _gpu;

    private readonly RenderGraph _graph;

    private readonly IShaderCompiler _compiler;

    private readonly GpuTextures _textures;

    private readonly GpuFailures _failures;

    // The module of the failures' material shader, which a mesh draws with in place of a material that failed.
    private readonly AssetHandle<Shader> _failureModule;

    // The struct of the failures' material shader.
    private readonly ShaderTypeArgument _failure;

    private readonly GpuResourceCache<Material, Material> _materials;

    // The material shaders, by the id of each one's module.
    private readonly GpuResourceCache<MaterialShader, MaterialShader> _shaders;

    private readonly Dictionary<MaterialInstance, RowEntry> _rows = [];

    private readonly List<byte> _pool = [];

    // The ranges of the pool that rows have.
    private readonly RangeAllocator _poolRanges = new();

    // The texture params that the row that is packed now asked for, and the heap id that each one got.
    private readonly List<(MaterialParam Param, uint Id)> _packedTextures = [];

    // The look of the last change of each asset whose file changed in this run. A new row does not know what its
    // material was before, and takes its look from here: the number is of the change and not of the row, as each value
    // that a game sets in a slot is a new row.
    private readonly Dictionary<ulong, int> _changedAssets = [];

    // The number of the last look that a material got (GpuMaterial.Look). A material has 1 when it is new and none of
    // its files changed.
    private int _lastLook = 1;

    // The time of the last call of Update, as RenderFrame.AppSec: the time of each ask until the next call.
    private double _nowSec;

    private readonly AssetHandle<Shader> _defaultsModule;

    internal GpuMaterials(
        Assets assets,
        GpuResources gpu,
        RenderGraph graph,
        IShaderCompiler compiler,
        GpuTextures textures,
        GpuFailures failures,
        Log log
    )
    {
        _assets = assets;
        _failures = failures;
        _gpu = gpu;
        _graph = graph;
        _compiler = compiler;
        _textures = textures;
        _materials = new GpuResourceCache<Material, Material>(this, log);
        _shaders = new GpuResourceCache<MaterialShader, MaterialShader>(this, log);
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
    /// Counts the changes of a <see cref="GpuMaterial"/>: its shader, its row, its flags or its look.
    /// </summary>
    internal int Version { get; private set; }

    /// <summary>
    /// How many materials and material shaders load.
    /// </summary>
    internal int PendingCount { get; private set; }

    // The bytes of the GpuMaterialProperties before each row. The twin of
    // MaterialPropertiesBytes in Surface/MaterialSurface.slang, which takes the size of the Slang twin.
    private static int PropertiesBytes => Unsafe.SizeOf<GpuMaterialProperties>();

    // The ids under which the failures' rows are kept: no material asset has them.
    private static ReadOnlySpan<ulong> FailureMaterialIds => [ulong.MaxValue - 2, ulong.MaxValue - 1, ulong.MaxValue];

    // The colors of the solid failures, as the debugging doc names them.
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
        if (!TryGet(effect, out GpuMaterial material) || _rows[effect].Bytes == 0)
            return false;

        shader = material.Type;
        bytes = CollectionsMarshal.AsSpan(_pool).Slice((int)material.Row, _rows[effect].Bytes);

        return true;
    }

    /// <summary>
    /// The default row of the material shader <paramref name="shader"/>: the params of its struct as its initializers
    /// give them, which a material that leaves a param out takes.
    /// </summary>
    /// <remarks>
    /// The first ask loads the shader and reads the row on the GPU.
    /// </remarks>
    /// <param name="shader">The module of the shader.</param>
    /// <param name="bytes">The row, packed as <see cref="TryGetParams"/> packs a row. It holds until the next
    /// <see cref="Update"/>.</param>
    /// <returns><see cref="GpuState.Ready"/> when <paramref name="bytes"/> holds the row,
    /// <see cref="GpuState.Loading"/> while it is read, or <see cref="GpuState.Failed"/>.</returns>
    public GpuState GetDefaultParams(AssetHandle<Shader> shader, out ReadOnlySpan<byte> bytes)
    {
        GpuResource<MaterialShader> info = _shaders.Get(shader.Id);
        bytes = info.Value?.Defaults;

        return info.State;
    }

    /// <summary>
    /// Loads again what is here from the asset with <paramref name="id"/>, as its file changed.
    /// </summary>
    internal void Reload(ulong id)
    {
        _changedAssets[id] = ++_lastLook;
        _materials.Reload(id);
        _shaders.Reload(id);
    }

    /// <summary>
    /// Takes in what loaded, unloads each row that nothing asked for since <paramref name="keepSinceSec"/>, reads the
    /// default rows of new material shaders, packs the rows that changed, and asks for the materials buffer.
    /// </summary>
    /// <remarks>
    /// The frame's <see cref="RenderFrame.AppSec"/> is the time of its asks.
    /// </remarks>
    internal void Update(in RenderFrame frame, double keepSinceSec)
    {
        _nowSec = frame.AppSec;
        _materials.Update(frame, keepSinceSec);
        _shaders.Update(frame, keepSinceSec);
        UnloadUnused(keepSinceSec);
        int pending = 0;
        foreach ((MaterialInstance instance, RowEntry row) in _rows)
        {
            if (!Pack(instance, row))
                pending++;
        }

        Rows = _graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(CoreResources.Materials, _pool.Count, minBytes: MinPoolBytes)
        );
        if (frame.LacksResource)
            return;

        _gpu.ReportUse(Rows, _poolRanges.UsedCount);
        foreach ((MaterialInstance instance, RowEntry row) in _rows)
        {
            if (row.IsSent || row.Offset == uint.MaxValue)
                continue;

            // The properties of the material asset are before the row of its struct.
            int start = (int)row.Offset - PropertiesBytes;
            ReadOnlySpan<byte> bytes = CollectionsMarshal.AsSpan(_pool).Slice(start, row.Bytes + PropertiesBytes);
            if (_gpu.Upload(frame, Rows, bytes, (ulong)start))
                CollectionsMarshal.GetValueRefOrNullRef(_rows, instance) = row with { IsSent = true };
        }

        PendingCount = pending;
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
        foreach ((MaterialParam param, _) in row.Textures)
        {
            _textures.Get(param, out _, out _);
        }

        material = row.Material;

        return row.Offset != uint.MaxValue && !row.IsWaiting;
    }

    /// <summary>
    /// The row of a solid failure of <paramref name="kind"/>.
    /// </summary>
    internal bool TryGetFailure(AssetFailureKind kind, out GpuMaterial material) =>
        TryGet(
            new MaterialInstance { Handle = new AssetHandle<Material>(FailureMaterialIds[(int)kind]) },
            out material
        );

    private static int Align(int bytes) => (bytes + RowAlignment - 1) / RowAlignment * RowAlignment;

    // The alpha mode of material: its own, or the one of its transparency.
    private static AlphaMode GetAlphaMode(Material? material) =>
        material?.AlphaMode
        ?? material?.Transparency switch
        {
            Transparency.Masked => AlphaMode.Mask,
            Transparency.Transparent => AlphaMode.Blend,
            Transparency.Opaque or null => AlphaMode.Opaque,
            _ => AlphaMode.Opaque,
        };

    // What the material asset says beyond its params, as the shader reads it before the row of the struct. A
    // translucent material shader with no specular transmission of its own lets one less its alpha through.
    private static GpuMaterialProperties GetProperties(Material? material, AlphaMode alphaMode, bool isTranslucent)
    {
        MaterialTransmission transmission = material?.Transmission ?? _noTransmission;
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

    // The render phase of a material: a material that light goes through is transmissive, whatever its alpha mode; else
    // a blend of any kind is transparent. Source: MaterialProperties::render_phase_type, Bevy v0.20.1
    // (https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_pbr/src/material.rs).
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

    // Packs a param into the words of its field: one that sets a color from its RGBA, and one that sets no color from
    // its XYZW.
    private static void PackNumbers(MaterialParam param, bool isColor, Span<uint> into)
    {
        ReadOnlySpan<float> values = isColor
            ? [param.R, param.G, param.B, param.A]
            : [param.X, param.Y, param.Z, param.W];
        for (int i = 0; i < into.Length && i < values.Length; i++)
        {
            into[i] = BitConverter.SingleToUInt32Bits(values[i]);
        }
    }

    // Packs a texture's heap id into its field, and its sampler's into the SamplerRef field named for it.
    private static void PackTexture(
        ImmutableArray<ShaderField> fields,
        string texture,
        uint id,
        uint sampler,
        Span<uint> words
    )
    {
        foreach (ShaderField field in fields)
        {
            if (field.Name == texture)
                words[(int)field.Offset / 4] = id;
            else if (field.Struct == "SamplerRef" && IsSamplerOf(field.Name, texture))
                words[(int)field.Offset / 4] = sampler;
        }

        static bool IsSamplerOf(string field, string texture) =>
            field.Length == texture.Length + "Sampler".Length
            && field.StartsWith(texture, StringComparison.Ordinal)
            && field.EndsWith("Sampler", StringComparison.Ordinal);
    }

    // Packs the row of instance when its material and shader are known and it changed.
    // Returns: False while it loads.
    private bool Pack(MaterialInstance instance, RowEntry row)
    {
        int failure = FailureMaterialIds.IndexOf(instance.Handle.Id);
        Material? material = null;
        if (failure < 0)
        {
            GpuResource<Material> loaded = _materials.Get(instance.Handle.Id);
            if (loaded.State == GpuState.Loading)
                return false;

            // The material failed: it draws as the failure of a material, whose row is its own.
            if (loaded.Value is null)
                return PointAtFailure(instance, row, AssetFailureKind.Material, instance.Handle.Id);

            material = loaded.Value;
        }

        AssetHandle<Shader> shader = material?.Shader ?? _failureModule;
        GpuResource<MaterialShader> found = _shaders.Get(shader.Id);
        if (found.State == GpuState.Loading)
            return false;

        if (found.Value is not { } info)
        {
            // A failure's own shader that failed leaves nothing to wait for: its meshes draw nothing.
            return failure >= 0 || PointAtFailure(instance, row, AssetFailureKind.Shader, shader.Id);
        }

        // A material or a shader that loaded again, a value that was set in the material, or a texture that changed on
        // the GPU, packs the row again. The values are read before the row is packed, so a set in between packs it
        // again in the next frame.
        AlphaMode alphaMode = GetAlphaMode(material);
        GpuMaterialProperties properties = GetProperties(material, alphaMode, info.IsTranslucent);
        MaterialValues values = new(
            material?.Params,
            material?.Params.Version ?? 0,
            properties,
            material?.CastsShadows,
            material?.IsDoubleSided ?? false
        );
        bool isPacked =
            row.Offset != uint.MaxValue
            && row.Values == values
            && ReferenceEquals(row.Source, material)
            && ReferenceEquals(row.Defaults, info.Defaults)
            && row.TexturesReplaced == _textures.ReplacedCount;
        if (isPacked && !row.IsWaiting)
            return true;

        // A row that waits for a texture is packed again only when a texture came or failed.
        if (isPacked && row.TexturesVersion == _textures.Version)
            return false;

        // Asked before the row asks for its textures again, as it still names the ones that it was packed with. A
        // row that showed a failure was packed from no material.
        bool isRemade =
            !ReferenceEquals(row.Source, material)
            || !ReferenceEquals(row.Defaults, info.Defaults)
            || (row.TexturesReplaced != _textures.ReplacedCount && HasReplacedTexture(row));
        int size = Align(info.Defaults.Length);
        uint offset = row.Offset;
        if (row.Offset == uint.MaxValue || row.Bytes != size)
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

        MemoryMarshal.Write(CollectionsMarshal.AsSpan(_pool)[((int)offset - PropertiesBytes)..], in properties);
        BatchPhase phase = GetPhase(alphaMode, properties.SpecularTransmission != 0);
        InstanceBits flags = info.IsPorous ? InstanceBits.Porous : InstanceBits.None;
        uint failed = 0;
        if (packed.Misfit is { } misfit)
            failed = _failures.Get(AssetFailureKind.Param, misfit, $"the param does not fit {info.Type.Type}.");
        else if (packed.FailedTexture != 0)
        {
            failed = _failures.Get(
                AssetFailureKind.Texture,
                GpuFailures.GetName(_assets, packed.FailedTexture),
                "the texture did not load."
            );
        }

        int look = row.Material.Look;
        if (look == 0)
        {
            // The row is new, or its material was unloaded and its files can have changed since.
            look = GetChangedLook(instance.Handle, shader);
        }
        else if (isRemade)
        {
            // The rows that come later take this look too. One that came while the change still loaded has a lower
            // look, and shows the file as it was.
            look = ++_lastLook;
            _changedAssets[instance.Handle.Id] = look;
        }

        bool castsShadows = values.CastsShadows ?? phase is BatchPhase.Opaque or BatchPhase.Masked;
        GpuMaterial gpuMaterial = new(
            info.Type,
            phase,
            alphaMode,
            values.IsDoubleSided,
            castsShadows,
            offset,
            flags,
            failed,
            look
        );
        // The version also changes when the last texture of the row arrives, so that its instances are made then, and
        // when the cutoff changes, so that the kept shadow maps and probes draw the new holes.
        bool isWaiting = packed.State == GpuState.Loading;
        bool isCutChanged = row.Values.Properties.AlphaCutoff != properties.AlphaCutoff;
        if (gpuMaterial != row.Material || isWaiting != row.IsWaiting || isCutChanged)
            Version++;

        CollectionsMarshal.GetValueRefOrNullRef(_rows, instance) = new RowEntry(
            offset,
            size,
            values,
            isWaiting,
            _textures.Version,
            gpuMaterial,
            false,
            [.. _packedTextures],
            row.AskedSec,
            material,
            info.Defaults,
            _textures.ReplacedCount
        );

        return !isWaiting;
    }

    // The look of the last change of the material, of its shader or of a texture of the row that was packed now, or 1
    // when none changed in this run. What is kept from the look of a mesh can show the material as it was before.
    private int GetChangedLook(AssetHandle<Material> material, AssetHandle<Shader> shader)
    {
        int look = Math.Max(
            _changedAssets.GetValueOrDefault(material.Id, 1),
            _changedAssets.GetValueOrDefault(shader.Id, 1)
        );
        foreach ((MaterialParam param, _) in _packedTextures)
        {
            look = Math.Max(look, _changedAssets.GetValueOrDefault(param.Texture.Id, 1));
        }

        return look;
    }

    // Whether a texture that row was packed with is another one on the GPU now.
    private bool HasReplacedTexture(in RowEntry row)
    {
        foreach ((MaterialParam param, uint packed) in row.Textures)
        {
            _textures.Get(param, out uint now, out _);
            if (now != packed)
                return true;
        }

        return false;
    }

    // Points the row of instance at the row of a failure, once that row is packed.
    private bool PointAtFailure(MaterialInstance instance, RowEntry row, AssetFailureKind kind, ulong failed)
    {
        if (!TryGetFailure(kind, out GpuMaterial material))
            return false;

        string reason =
            (kind == AssetFailureKind.Material ? _materials.GetError(failed) : _shaders.GetError(failed))
            ?? "it did not load.";
        material = material with { Failure = _failures.Get(kind, GpuFailures.GetName(_assets, failed), reason) };
        if (row.Material != material)
        {
            Free(row);
            CollectionsMarshal.GetValueRefOrNullRef(_rows, instance) = RowEntry.None with
            {
                Offset = material.Row,
                Material = material,
                IsSent = true,
                AskedSec = row.AskedSec,
            };
            Version++;
        }

        return true;
    }

    // Gets a range of the pool for a row. Its bytes are what a row before it left, so the caller writes all of them.
    private int Allocate(int size)
    {
        int offset = _poolRanges.Allocate(size);
        if (_pool.Count < _poolRanges.End)
            CollectionsMarshal.SetCount(_pool, _poolRanges.End);

        return offset;
    }

    // Gives the bytes of row back to the pool. A row that points at the row of a failure has none.
    private void Free(in RowEntry row)
    {
        if (row.Bytes > 0)
            _poolRanges.Free((int)row.Offset - PropertiesBytes, row.Bytes + PropertiesBytes);
    }

    // Unloads each row that nothing asked for since keepSinceSec. The rows of the failures stay.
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

    // Packs the params of a slot, over those of its material, into words, each into the field of
    // fields that it names. It notes each texture param that the row asks for.
    // A texture's heap id goes into its TextureRef field, and its sampler's into the SamplerRef field
    // named for it with "Sampler" after. A texture given to a field that is no texture, or numbers to one that is,
    // fits nothing and leaves the field as it was. A field that no param sets stays as it was.
    // Returns:
    // Loading while a texture loads, the id of the first texture that failed, which packs as none, and the first
    // field that no param fits.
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
            {
                continue;
            }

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

            if (!isTexture)
            {
                PackNumbers(param, isColor, words.Slice((int)field.Offset / 4, (int)field.Bytes / 4));

                continue;
            }

            if (texture == 0)
                continue;

            GpuState got = _textures.Get(param, out uint id, out uint sampler);
            _packedTextures.Add((param, id));
            PackTexture(fields, field.Name, id, sampler, words);
            if (got == GpuState.Failed && failedTexture == 0)
                failedTexture = texture;
            else if (got == GpuState.Loading)
                state = GpuState.Loading;
        }

        return (state, failedTexture, misfit);
    }

    Task<Result<Material>> IGpuUpload<Material, Material>.LoadAsync(ulong id, CancellationToken cancel) =>
        _assets.LoadAsync(new AssetHandle<Material>(id), null, cancel);

    /// <summary>
    /// Takes the material as it is: what goes on the GPU is the row of each of its instances.
    /// </summary>
    GpuResource<Material> IGpuUpload<Material, Material>.Upload(in RenderFrame frame, ulong id, Material source) =>
        new(GpuState.Ready, source);

    /// <summary>
    /// Does nothing: the rows of the material's instances unload on their own.
    /// </summary>
    void IGpuUpload<Material, Material>.Destroy(ulong id, Material value) { }

    /// <summary>
    /// Reflects the material shader of the module with <paramref name="id"/>: the struct named for its file.
    /// </summary>
    async Task<Result<MaterialShader>> IGpuUpload<MaterialShader, MaterialShader>.LoadAsync(
        ulong id,
        CancellationToken cancel
    )
    {
        AssetHandle<Shader> module = new(id);
        ShaderTypeArgument type =
            module == _failureModule ? _failure : ShaderTypeArgument.CreateForMaterial(_assets, module);
        Result<ImmutableArray<ShaderField>> fields = await _compiler.ReflectAsync(type, cancel).ConfigureAwait(false);
        if (!fields.Ok)
            return Result.Failure(fields.Error);

        int size = 0;
        foreach (ShaderField field in fields.Value)
        {
            size = Math.Max(size, (int)(field.Offset + field.Bytes));
        }

        // The material contract's translucent shader, as Glass, declares Translucent = 1. One that declares none is
        // not.
        Result<long> translucent = await _compiler
            .ReflectConstantAsync(type, "Translucent", cancel)
            .ConfigureAwait(false);

        // A shader whose light goes through gaps, as Foliage, declares Porous = 1.
        Result<long> porous = await _compiler.ReflectConstantAsync(type, "Porous", cancel).ConfigureAwait(false);

        return Result.Success(
            new MaterialShader(
                type,
                fields.Value,
                size,
                new ResourceHandle<GpuBuffer>($"Material defaults {id}"),
                translucent.Ok && translucent.Value != 0,
                porous.Ok && porous.Value != 0
            )
        );
    }

    /// <summary>
    /// Reads the default row of the shader on the GPU: the first call records the pass that writes it into a buffer
    /// that the CPU reads back, and the call after the read takes the row.
    /// </summary>
    GpuResource<MaterialShader> IGpuUpload<MaterialShader, MaterialShader>.Upload(
        in RenderFrame frame,
        ulong id,
        MaterialShader source
    )
    {
        // Asked in each frame until the row is read, so that the buffer stays.
        Result<GpuBuffer> row = _gpu.TryGetBuffer(
            new BufferDescription(
                source.DefaultsBuffer,
                Align(source.Bytes),
                BufferUsages.Storage | BufferUsages.Readback
            )
        );
        if (source.Read is { } read)
        {
            if (!read.IsCompleted)
                return new GpuResource<MaterialShader>(GpuState.Loading, null);

            if (read is not { IsCompletedSuccessfully: true, Result: { } defaults })
                return new GpuResource<MaterialShader>(GpuState.Failed, null);

            source.Defaults = defaults;

            return new GpuResource<MaterialShader>(GpuState.Ready, source);
        }

        ShaderEntry entry = new()
        {
            Module = _defaultsModule,
            Name = "WriteMaterialDefaults",
            Stage = ShaderStage.Compute,
            TypeArguments = [source.Type],
        };
        GpuState state = _gpu.GetState(entry);
        if (state == GpuState.Failed || !row.Ok)
            return new GpuResource<MaterialShader>(GpuState.Failed, null);

        // While the shader is built again, what was built before writes the row of the file as it was.
        if (state != GpuState.Ready)
            return new GpuResource<MaterialShader>(GpuState.Loading, null);

        _graph
            .Compute("Write material defaults", entry, new GpuConstants(row.Value.Id), RenderStage.Prepare)
            .Writes(row.Value)
            .Dispatch(1);
        _graph.ReadBack(row.Value, RenderStage.Prepare);
        source.Read = ReadDefaultsAsync(row.Value, source.Bytes);

        return new GpuResource<MaterialShader>(GpuState.Loading, null);
    }

    /// <summary>
    /// Does nothing: a material shader has nothing on the GPU.
    /// </summary>
    void IGpuUpload<MaterialShader, MaterialShader>.Destroy(ulong id, MaterialShader value) { }

    private async Task<byte[]?> ReadDefaultsAsync(GpuBuffer buffer, int size)
    {
        Result<ReadOnlyMemory<byte>> read = await _gpu.ReadBackAsync(buffer, 0, size, CancellationToken.None)
            .ConfigureAwait(false);

        return read.Ok ? read.Value.ToArray() : null;
    }

    // What a row shows of its material beyond the reference, which the game thread can set while it is drawn. The
    // params count their own changes. The properties are a copy, as the CLI also sets a member of the transmission in
    // its place.
    private readonly record struct MaterialValues(
        MaterialParamDictionary? Params,
        long ParamsVersion,
        GpuMaterialProperties Properties,
        bool? CastsShadows,
        bool IsDoubleSided
    );

    // A material's row: its byte offset in the pool, or none yet; its size, or 0 when it has no bytes of its own; the
    // values of the material that it was packed from; whether it waits for a texture, and the
    // GpuTextures.Version it was packed at; its GpuMaterial; whether its bytes are on the
    // GPU; the texture params that it asks for, with the heap id that it holds of each; the time of the frame that
    // last asked for it; and the material, the default row of its shader and the GpuTextures.ReplacedCount that it was
    // packed from.
    private readonly record struct RowEntry(
        uint Offset,
        int Bytes,
        MaterialValues Values,
        bool IsWaiting,
        int TexturesVersion,
        GpuMaterial Material,
        bool IsSent,
        ImmutableArray<(MaterialParam Param, uint Id)> Textures,
        double AskedSec,
        Material? Source,
        byte[]? Defaults,
        int TexturesReplaced
    )
    {
        /// <summary>
        /// A row that is not packed yet.
        /// </summary>
        public static RowEntry None => new(uint.MaxValue, 0, default, false, 0, default, false, [], 0, null, null, 0);
    }

    /// <summary>
    /// A material shader: its struct, its fields, the bytes of its struct, the buffer that its default row is read back
    /// from, and whether it declares itself translucent or porous.
    /// </summary>
    internal sealed record MaterialShader(
        ShaderTypeArgument Type,
        ImmutableArray<ShaderField> Fields,
        int Bytes,
        ResourceHandle<GpuBuffer> DefaultsBuffer,
        bool IsTranslucent,
        bool IsPorous
    )
    {
        /// <summary>
        /// Its default row: the params of its struct as its initializers give them, once read back from the GPU.
        /// </summary>
        public byte[] Defaults { get; set; } = [];

        /// <summary>
        /// The read of the default row, from the frame that records the pass that writes it.
        /// </summary>
        public Task<byte[]?>? Read { get; set; }
    }
}
