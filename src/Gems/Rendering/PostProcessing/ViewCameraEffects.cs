using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Media;

namespace Magic.PostProcessing;

/// <summary>
/// The pixel effects and the camera effects that hold at the camera of one view, and their params.
/// </summary>
/// <remarks>
/// The effects are in the order that the volumes first name them. It holds for the features of its view in its frame.
/// The gem that runs the pixel effects gives each pass <see cref="Params"/> and the effect's
/// <see cref="CameraEffect.ParamsOffset"/>, and mixes the effect's color with the picture's by
/// <see cref="CameraEffect.Weight"/>. The gem that owns a camera effect reads its params with <see cref="TryGet{T}"/>.
/// </remarks>
public readonly record struct ViewCameraEffects
{
    private readonly List<CameraEffect> _effects;

    // The params of the effects, as Params holds them.
    private readonly List<byte> _bytes;

    internal ViewCameraEffects(GpuBuffer buffer, List<CameraEffect> effects, List<byte> bytes)
    {
        Params = buffer;
        _effects = effects;
        _bytes = bytes;
    }

    public ReadOnlySpan<CameraEffect> Effects => CollectionsMarshal.AsSpan(_effects);

    /// <summary>
    /// The params of the effects, or none when the view has no effect.
    /// </summary>
    public GpuBuffer Params { get; }

    /// <summary>
    /// Gets the params of the camera effect whose struct <paramref name="effect"/> declares, and how much of the effect
    /// holds at the camera.
    /// </summary>
    /// <typeparam name="T">The twin of the effect's struct, which lays the params out.</typeparam>
    /// <returns>False when no volume at the camera has the effect.</returns>
    public bool TryGet<T>(AssetHandle<Shader> effect, out T values, out float weight)
        where T : unmanaged
    {
        values = default;
        weight = 0;
        int size = Unsafe.SizeOf<T>();
        foreach (CameraEffect found in Effects)
        {
            if (found.Shader.Module != effect || found.ParamsOffset + size > _bytes.Count)
                continue;

            values = MemoryMarshal.Read<T>(CollectionsMarshal.AsSpan(_bytes)[(int)found.ParamsOffset..]);
            weight = found.Weight;

            return true;
        }

        return false;
    }
}
