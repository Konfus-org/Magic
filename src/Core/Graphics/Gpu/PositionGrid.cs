using System.Numerics;

namespace Magic.Graphics.Gpu;

/// <summary>
/// The grid that the positions of a mesh are packed on: a step along each axis that is a power of two, and a centre
/// that is a whole number of steps from the origin of the mesh's space.
/// </summary>
/// <remarks>
/// <para>
/// A position is its count of steps from the centre, in 16 bits. The step of an axis is the least power of two that
/// puts each position of the mesh within the 16 bits, and no less than the spacing of the floats at the mesh's
/// farthest coordinate. So the shader gets each grid point back as an exact float: the count times the step is exact,
/// and so is its sum with the centre.
/// </para>
/// <para>
/// The grids of two meshes have common points: each point of the coarser grid is a point of the finer one. So two
/// meshes that share a vertex whose coordinates are on the coarser grid of the two draw it at the same place, bit for
/// bit, and no pixel between them is left open. With the bounds of each mesh as the range of its 16 bits
/// (<c>meshopt_quantizeUnorm</c> on its own), two terrain tiles put a vertex of their common border up to a
/// millimetre apart, and the sky showed through as a line. This grid is Magic's own, with no source.
/// </para>
/// </remarks>
/// <param name="Center">The middle of the mesh's box, moved to the nearest grid point.</param>
/// <param name="HalfExtents">The half extents of the box about <paramref name="Center"/>, which holds the mesh.</param>
/// <param name="Steps">The metres of a step along each axis.</param>
/// <param name="Exponents">The power of two of each step plus <see cref="ExponentBias"/>, a byte for each axis from
/// the low byte up: what the mesh's row gives the shader.</param>
internal readonly record struct PositionGrid(Vector3 Center, Vector3 HalfExtents, Vector3 Steps, uint Exponents)
{
    /// <summary>
    /// The count that packs the centre: the middle of 16 bits.
    /// </summary>
    private const int CenterCount = 32768;

    /// <summary>
    /// What <see cref="Exponents"/> adds to a power of two, so that it is a byte.
    /// </summary>
    private const int ExponentBias = 128;

    /// <summary>
    /// The most steps from the centre to a face of the box before the centre moves to a grid point. The move is at
    /// most half a step, so a position stays within 32767 steps of the centre.
    /// </summary>
    private const float StepsToFace = 32766;

    /// <summary>
    /// The bits of a float's fraction less one: a coordinate of that many steps and each smaller one is a float.
    /// </summary>
    private const int ExactBits = 22;

    private const int LeastExponent = -100;

    /// <summary>
    /// The grid of a mesh whose box has the centre <paramref name="center"/> and the half extents
    /// <paramref name="halfExtents"/>.
    /// </summary>
    public static PositionGrid Fit(Vector3 center, Vector3 halfExtents)
    {
        (float centerX, float halfX, float stepX, uint exponentX) = FitAxis(center.X, halfExtents.X);
        (float centerY, float halfY, float stepY, uint exponentY) = FitAxis(center.Y, halfExtents.Y);
        (float centerZ, float halfZ, float stepZ, uint exponentZ) = FitAxis(center.Z, halfExtents.Z);

        return new PositionGrid(
            new Vector3(centerX, centerY, centerZ),
            new Vector3(halfX, halfY, halfZ),
            new Vector3(stepX, stepY, stepZ),
            exponentX | (exponentY << 8) | (exponentZ << 16)
        );
    }

    /// <summary>
    /// The count of steps of <paramref name="value"/> from <paramref name="center"/>, plus
    /// <see cref="CenterCount"/>, in 16 bits.
    /// </summary>
    public static uint GetCount(float value, float center, float step) =>
        (uint)Math.Clamp((int)MathF.Round((value - center) / step) + CenterCount, 0, ushort.MaxValue);

    /// <summary>
    /// The step along an axis of the grid of a mesh that reaches <paramref name="half"/> from its centre and whose
    /// farthest coordinate is <paramref name="reach"/> from the origin. A mesh with a smaller half extent and a
    /// smaller reach never has a coarser step.
    /// </summary>
    public static float GetStep(float half, float reach) => MathF.ScaleB(1, GetExponent(half, reach));

    private static (float Center, float Half, float Step, uint Exponent) FitAxis(float center, float half)
    {
        int exponent = GetExponent(half, MathF.Abs(center) + half);
        float step = MathF.ScaleB(1, exponent);
        float snapped = MathF.Round(center / step) * step;

        return (snapped, half + MathF.Abs(center - snapped), step, (uint)(exponent + ExponentBias));
    }

    private static int GetExponent(float half, float reach)
    {
        // The least step that fits the box. The logarithm rounds, so the step is checked against the box both ways:
        // a wider box never has a finer step, which the Terrain gem needs for the borders of its tiles.
        int exponent = LeastExponent;
        if (half > 0)
        {
            exponent = Math.Max(exponent, (int)MathF.Ceiling(MathF.Log2(half / StepsToFace)));
            while (half / MathF.ScaleB(1, exponent) > StepsToFace)
            {
                exponent++;
            }

            while (exponent > LeastExponent && half / MathF.ScaleB(1, exponent - 1) <= StepsToFace)
            {
                exponent--;
            }
        }

        // No less than the floats' spacing at the box's farthest coordinate.
        if (reach > 0)
            exponent = Math.Max(exponent, Math.ILogB(reach) - ExactBits);

        return exponent;
    }
}
