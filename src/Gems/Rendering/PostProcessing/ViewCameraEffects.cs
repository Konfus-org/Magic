using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Media;

namespace Magic.PostProcessing;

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
    public IReadOnlyList<CameraEffect> Effects => EffectList;

    /// <summary>
    /// The params of the effects, or none when the view has no effect.
    /// </summary>
    public GpuBuffer Params { get; internal set; }

    /// <summary>
    /// The effects, which the volume effects step writes.
    /// </summary>
    internal List<CameraEffect> EffectList { get; } = [];

    /// <summary>
    /// The params of the effects, as <see cref="Params"/> holds them, which the volume effects step writes.
    /// </summary>
    internal List<byte> Bytes { get; } = [];

    /// <summary>
    /// Gets the params of the camera effect whose struct <paramref name="effect"/> declares, as
    /// <typeparamref name="T"/> lays them out, and how much of the effect holds at the camera. False when no volume at
    /// the camera has it.
    /// </summary>
    /// <typeparam name="T">The twin of the effect's struct.</typeparam>
    public bool TryGet<T>(AssetHandle<Shader> effect, out T values, out float weight)
        where T : unmanaged
    {
        values = default;
        weight = 0;
        int size = Unsafe.SizeOf<T>();
        foreach (CameraEffect found in EffectList)
        {
            if (found.Shader.Module != effect || found.ParamsOffset + size > Bytes.Count)
                continue;

            values = MemoryMarshal.Read<T>(CollectionsMarshal.AsSpan(Bytes)[(int)found.ParamsOffset..]);
            weight = found.Weight;

            return true;
        }

        return false;
    }

    internal void Clear()
    {
        Params = GpuBuffer.None;
        EffectList.Clear();
        Bytes.Clear();
    }
}
