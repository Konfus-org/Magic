using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Media;

namespace Magic.Graphics.Resources;

/// <summary>
/// A vertex as the vertex pool holds it, 24 bytes where <see cref="Vertex"/> has 52. The twin of <c>GpuVertex</c> in
/// <c>World/World.slang</c>, which unpacks it.
/// </summary>
/// <remarks>
/// <para>
/// The position is 3 unorm values of 16 bits in the bounds of the mesh (the centre and
/// the half extents of its <c>GpuMesh</c> row): <c>meshopt_quantizeUnorm</c> of meshoptimizer. The normal and the tangent are
/// octahedral, 2 snorm values of 16 bits each: <c>meshopt_encodeFilterOct</c> of meshoptimizer with 16 bits. The
/// high half of <see cref="PositionZFlags"/> is the sign of the tangent in bit 15, and the occlusion in the other 15
/// bits, unorm.
/// </para>
/// <para>
/// Source: meshoptimizer (https://github.com/zeux/meshoptimizer), tag v1.3, commit
/// 9e1f07b159d3cb777f1c67ed31fc11fd117986f4, MIT: <c>meshopt_encodeFilterOct</c> in <c>src/vertexfilter.cpp</c> and
/// <c>meshopt_quantizeUnorm</c> and <c>meshopt_quantizeSnorm</c> in <c>src/quantization.cpp</c>, ported here to C#.
/// Changes from the source: a normal or a tangent of no length is the pair 0x80008000, which no vector encodes to, so
/// that it decodes to zero; and the position takes the bounds of its mesh. The notice is in
/// <c>THIRD-PARTY-NOTICES.md</c> of the shaders of Core.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuVertex
{
    /// <summary>
    /// Bytes per vertex in the pool.
    /// </summary>
    public const int Size = 24;

    public uint PositionXy;

    public uint PositionZFlags;

    public uint Normal;

    public uint Tangent;

    public Vector2 Uv;

    private const uint ZeroOctahedral = 0x80008000u;

    /// <summary>
    /// Packs <paramref name="vertex"/> into the bounds of its mesh.
    /// </summary>
    public static GpuVertex Pack(in Vertex vertex, Vector3 center, Vector3 halfExtents)
    {
        Vector3 unit = new(
            GetUnit(vertex.Position.X, center.X, halfExtents.X),
            GetUnit(vertex.Position.Y, center.Y, halfExtents.Y),
            GetUnit(vertex.Position.Z, center.Z, halfExtents.Z)
        );
        uint occlusion = (uint)QuantizeSnorm(Math.Clamp(vertex.Occlusion, 0, 1), 16);
        uint signBit = vertex.Tangent.W < 0 ? 0x8000u : 0u;

        return new GpuVertex
        {
            PositionXy = QuantizeUnorm(unit.X) | (QuantizeUnorm(unit.Y) << 16),
            PositionZFlags = QuantizeUnorm(unit.Z) | ((occlusion | signBit) << 16),
            Normal = EncodeOctahedral(vertex.Normal),
            Tangent = EncodeOctahedral(new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z)),
            Uv = vertex.Uv,
        };
    }

    /// <summary>
    /// The place of a coordinate in the bounds, from 0 at the least to 1 at the greatest.
    /// </summary>
    private static float GetUnit(float value, float center, float halfExtent) =>
        halfExtent > 0 ? ((value - center) / halfExtent * 0.5f) + 0.5f : 0.5f;

    // meshopt_quantizeUnorm with 16 bits.
    private static uint QuantizeUnorm(float value) => (uint)((Math.Clamp(value, 0, 1) * 65535f) + 0.5f);

    // meshopt_quantizeSnorm: the value as a signed integer of the bits, though occlusion uses its 15 positive bits.
    private static int QuantizeSnorm(float value, int bits)
    {
        float scale = (1 << (bits - 1)) - 1;
        float rounding = value >= 0 ? 0.5f : -0.5f;

        return (int)((Math.Clamp(value, -1, 1) * scale) + rounding);
    }

    // meshopt_encodeFilterOct: the octahedral pair of a unit vector, 2 snorm values of 16 bits.
    private static uint EncodeOctahedral(Vector3 vector)
    {
        float length = MathF.Abs(vector.X) + MathF.Abs(vector.Y) + MathF.Abs(vector.Z);
        if (length == 0)
            return ZeroOctahedral;

        float x = vector.X / length;
        float y = vector.Y / length;
        float u = vector.Z >= 0 ? x : (1 - MathF.Abs(y)) * (x >= 0 ? 1f : -1f);
        float v = vector.Z >= 0 ? y : (1 - MathF.Abs(x)) * (y >= 0 ? 1f : -1f);

        return (uint)(QuantizeSnorm(u, 16) & 0xFFFF) | ((uint)(QuantizeSnorm(v, 16) & 0xFFFF) << 16);
    }
}
