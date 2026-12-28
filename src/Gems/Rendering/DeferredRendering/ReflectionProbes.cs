using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The reflection probes that the shading of a view reads, which a gem gives for each view that sees one.
/// </summary>
/// <remarks>
/// Inside a probe's box, a surface reflects the probe's cube of light in place of the room light fill.
/// </remarks>
/// <param name="Constants">
/// The <see cref="GpuReflectionProbes"/> of the view, linked to the light of each probe.
/// </param>
public readonly record struct ReflectionProbes(GpuBuffer Constants);

/// <summary>
/// The twin of <c>GpuReflectionProbe</c> in <c>DeferredRendering/ReflectionProbes.slang</c>: one probe's place, boxes
/// and light.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuReflectionProbe
{
    /// <summary>
    /// The point in the world that the cube was drawn from.
    /// </summary>
    public Vector3 Center;

    /// <summary>
    /// The constants of the probe's filtered light (<see cref="EnvironmentLight"/>).
    /// </summary>
    public GpuBuffer Environment;

    /// <summary>
    /// The turn of the probe's boxes in the world, as a quaternion.
    /// </summary>
    public Quaternion Rotation;

    /// <summary>
    /// Half the metres of the box round <see cref="Center"/> that the probe lights, along each of its axes.
    /// </summary>
    public Vector3 HalfSize;

    /// <summary>
    /// The part of the box's size, along each axis, over which the probe's light fades to none at each face (Bevy's
    /// <c>falloff</c>).
    /// </summary>
    public Vector3 Falloff;

    /// <summary>
    /// Half the metres of the box round <see cref="Center"/> that a reflection shows the cube on, along each of its
    /// axes (Bevy's <c>parallax_correction_bounds</c>).
    /// </summary>
    public Vector3 ReflectedHalfSize;
}

/// <summary>
/// The probes of a view, nearest the camera first, which <c>get_probe_specular</c> in
/// <c>DeferredRendering/ReflectionProbes.slang</c> reads as rows of <c>GpuReflectionProbe</c>.
/// </summary>
/// <remarks>
/// The first row whose <see cref="GpuReflectionProbe.Environment"/> is 0 ends the list.
/// </remarks>
[InlineArray(MaxCount)]
public struct GpuReflectionProbes : IEquatable<GpuReflectionProbes>
{
    /// <summary>
    /// The most probes that a view reads.
    /// </summary>
    public const int MaxCount = 8;

    private GpuReflectionProbe _first;

    public static bool operator ==(GpuReflectionProbes left, GpuReflectionProbes right) => left.Equals(right);

    public static bool operator !=(GpuReflectionProbes left, GpuReflectionProbes right) => !left.Equals(right);

    public readonly bool Equals(GpuReflectionProbes other) =>
        ((ReadOnlySpan<GpuReflectionProbe>)this).SequenceEqual(other);

    public override readonly bool Equals(object? obj) => obj is GpuReflectionProbes other && Equals(other);

    public override readonly int GetHashCode()
    {
        HashCode hash = default;
        foreach (GpuReflectionProbe item in (ReadOnlySpan<GpuReflectionProbe>)this)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }
}
