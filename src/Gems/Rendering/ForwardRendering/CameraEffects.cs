using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.Ecs.Components;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.ForwardRendering;

/// <summary>
/// The effects of the world that hold at a camera: for each view, the pixel effects and the camera effects at its
/// camera, each with its params as the volumes there blend them and with its weight.
/// </summary>
/// <remarks>
/// An effect is a material of a <see cref="PostProcessing"/> whose shader implements the pixel effect contract or
/// the camera effect contract. The
/// volumes apply in order of priority, the lowest first, and in the order of the world where two have the same: each
/// moves the params towards its own by its weight at the camera, as the point effects do at each point. The effects
/// run in the order that the volumes first name them. Render thread.
/// </remarks>
internal sealed class CameraEffects(IGraphicsApi gpu, Materials materials)
{
    private readonly List<Row> _rows = [];

    private readonly List<ViewCameraEffects> _views = [];

    /// <summary>
    /// The params of the effects of the view in work, one after the other.
    /// </summary>
    private readonly List<byte> _viewBytes = [];

    /// <summary>
    /// Takes the rows of the frame from <paramref name="scene"/>. An effect whose material still loads has none yet.
    /// </summary>
    public void Collect(SceneFrame scene)
    {
        _rows.Clear();
        foreach (PostVolume volume in scene.PostVolumes)
        {
            foreach (MaterialInstance effect in volume.Effects.Effects)
            {
                if (
                    effect.Handle != Handle<Material>.None
                    && materials.TryGetParams(effect, out _, out EffectKind kind, out _)
                    && kind != EffectKind.Point
                )
                    _rows.Add(new Row(_rows.Count, volume, effect));
            }
        }

        _rows.Sort(static (a, b) => (a.Volume.Priority, a.Order).CompareTo((b.Volume.Priority, b.Order)));
    }

    /// <summary>
    /// Blends the effects at <paramref name="camera"/> and uploads their params. With <paramref name="error"/> when
    /// the params were not uploaded: the view then has no effects.
    /// </summary>
    public ViewCameraEffects Upload(RenderGraph graph, int view, Vector3 camera, out string? error)
    {
        error = null;
        while (_views.Count <= view)
        {
            _views.Add(new ViewCameraEffects());
        }

        ViewCameraEffects effects = _views[view];
        effects.Clear();
        _viewBytes.Clear();
        foreach (Row row in _rows)
        {
            float weight = row.Volume.GetWeight(camera);
            if (
                weight <= 0
                || !materials.TryGetParams(
                    row.Effect,
                    out ShaderTypeArgument shader,
                    out EffectKind kind,
                    out ReadOnlySpan<byte> own
                )
            )
                continue;

            int index = effects.Find(shader);
            if (index < 0)
            {
                // The first volume with the effect: its params, whole.
                index = effects.Add(new CameraEffect(shader, kind, 0, (uint)_viewBytes.Count));
                _viewBytes.AddRange(own);

                // Whole numbers of 16 bytes, so that the struct of each effect starts where the shader can load it.
                CollectionsMarshal.SetCount(_viewBytes, (_viewBytes.Count + 15) & ~15);
            }

            // This layer covers its weight of what the layers under it left, and takes that part of the total, as
            // GetPointEffect of Effect/IPointEffect.slang does.
            CameraEffect effect = effects.Effects[index];
            float total = effect.Weight + (weight * (1 - effect.Weight));
            float part = weight / total;
            Span<float> blended = MemoryMarshal.Cast<byte, float>(
                CollectionsMarshal.AsSpan(_viewBytes).Slice((int)effect.ParamsOffset, own.Length / 4 * 4)
            );
            ReadOnlySpan<float> ownParams = MemoryMarshal.Cast<byte, float>(own[..(own.Length / 4 * 4)]);
            for (int i = 0; i < blended.Length; i++)
            {
                blended[i] = float.Lerp(blended[i], ownParams[i], part);
            }

            effects.Set(index, effect with { Weight = total });
        }

        if (effects.Effects.Count == 0)
            return effects;

        effects.SetBytes(CollectionsMarshal.AsSpan(_viewBytes));

        Result<GpuBuffer> buffer = gpu.GetBuffer(
            new BufferDescription(
                "View camera effects",
                (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(_viewBytes.Count, 256))
            ),
            view
        );
        if (!buffer.Ok || !graph.Upload(buffer.Value, CollectionsMarshal.AsSpan(_viewBytes)))
        {
            error = buffer.Ok ? "the upload ring has no room." : buffer.Error;
            effects.Clear();

            return effects;
        }

        effects.Params = buffer.Value;

        return effects;
    }

    /// <summary>
    /// One pixel or camera effect material of one volume: its place in the world's order, its volume and the material.
    /// </summary>
    private readonly record struct Row(int Order, PostVolume Volume, MaterialInstance Effect);
}

/// <summary>
/// One effect at the camera of a view: the struct of its shader, its kind, how much of it holds at the camera, from 0
/// to 1, and where its params start in <see cref="ViewCameraEffects.Params"/>, in bytes.
/// </summary>
public readonly record struct CameraEffect(ShaderTypeArgument Shader, EffectKind Kind, float Weight, uint ParamsOffset);

/// <summary>
/// The pixel effects and the camera effects that hold at the camera of one view, in the order that the volumes first
/// name them, and their params.
/// </summary>
/// <remarks>
/// A view keeps the same one from frame to frame. The gem that runs the pixel effects gives each pass
/// <see cref="Params"/> and the effect's <see cref="CameraEffect.ParamsOffset"/>, and mixes the effect's colour with
/// the picture's by <see cref="CameraEffect.Weight"/>. The gem that owns a camera effect reads its params with
/// <see cref="TryGet{T}"/>.
/// </remarks>
public sealed class ViewCameraEffects
{
    private readonly List<CameraEffect> _effects = [];

    /// <summary>
    /// The params of the effects, as <see cref="Params"/> holds them.
    /// </summary>
    private readonly List<byte> _bytes = [];

    public IReadOnlyList<CameraEffect> Effects => _effects;

    /// <summary>
    /// The params of the effects, or none when the view has no effect.
    /// </summary>
    public GpuBuffer Params { get; internal set; }

    /// <summary>
    /// Gets the params of the camera effect whose struct <paramref name="effect"/> declares, as <typeparamref name="T"/>
    /// lays them out, and how much of the effect holds at the camera. False when no volume at the camera has it.
    /// </summary>
    /// <typeparam name="T">The twin of the effect's struct.</typeparam>
    public bool TryGet<T>(Handle<Shader> effect, out T values, out float weight)
        where T : unmanaged
    {
        values = default;
        weight = 0;
        foreach (CameraEffect found in _effects)
        {
            int size = Marshal.SizeOf<T>();
            if (found.Shader.Module != effect || found.ParamsOffset + size > _bytes.Count)
                continue;

            values = MemoryMarshal.Read<T>(CollectionsMarshal.AsSpan(_bytes)[(int)found.ParamsOffset..]);
            weight = found.Weight;

            return true;
        }

        return false;
    }

    internal void Clear()
    {
        Params = GpuBuffer.None;
        _effects.Clear();
        _bytes.Clear();
    }

    internal void SetBytes(ReadOnlySpan<byte> bytes) => _bytes.AddRange(bytes);

    internal int Find(ShaderTypeArgument shader)
    {
        for (int i = 0; i < _effects.Count; i++)
        {
            if (_effects[i].Shader == shader)
                return i;
        }

        return -1;
    }

    internal int Add(CameraEffect effect)
    {
        _effects.Add(effect);

        return _effects.Count - 1;
    }

    internal void Set(int index, CameraEffect effect) => _effects[index] = effect;
}
