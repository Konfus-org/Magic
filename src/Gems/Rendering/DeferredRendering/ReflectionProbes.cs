using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.DeferredRendering;

/// <summary>
/// The reflection probes that the shading of a view reads, which a gem gives for each view that sees one. Inside a
/// probe's radius, a smooth surface that the probe sees reflects the probe's cube of light in place of the room light
/// fill.
/// </summary>
/// <param name="Constants">
/// The <see cref="GpuReflectionProbes"/> of the view, linked to the light and the distance cube of each probe.
/// </param>
public readonly record struct ReflectionProbes(GpuBuffer Constants);

/// <summary>
/// The twin of <c>GpuReflectionProbe</c> in <c>DeferredRendering/PbrFunctions.slang</c>: one probe's place, reach and
/// cubes.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuReflectionProbe
{
    /// <summary>
    /// The point in the world that the cube was drawn from.
    /// </summary>
    public Vector3 Centre;

    /// <summary>
    /// The metres from <see cref="Centre"/> that the probe's light reaches.
    /// </summary>
    public float Radius;

    /// <summary>
    /// The metres inside <see cref="Radius"/> over which the probe's light fades into the light behind it.
    /// </summary>
    public float Blend;

    /// <summary>
    /// The constants of the probe's filtered light (<see cref="EnvironmentLight"/>).
    /// </summary>
    public uint Environment;

    /// <summary>
    /// The heap id of the probe's distance cube: for each texel of each face, the metres from <see cref="Centre"/> to the
    /// surface that it sees. The faces lie side by side, as in the probe's light cube.
    /// </summary>
    public uint Distance;

    /// <summary>
    /// Texels along an edge of a face of the distance cube.
    /// </summary>
    public uint FaceSize;
}

/// <summary>
/// The probes of a view, nearest the camera first, which <c>get_probe_specular</c> in
/// <c>DeferredRendering/PbrFunctions.slang</c> reads as rows of <c>GpuReflectionProbe</c>. The first row whose
/// <see cref="GpuReflectionProbe.Environment"/> is 0 ends the list.
/// </summary>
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
