using System.Numerics;

namespace Magic.Graphics.Gpu;

// The grid that the positions of a mesh are packed on: a step along each axis that is a power of two, and a center
// that is a whole number of steps from the origin of the mesh's space.
// A position is its count of steps from the center, in 16 bits. The step of an axis is the least power of two that
// puts each position of the mesh within the 16 bits, and no less than the spacing of the floats at the mesh's
// farthest coordinate. So the shader gets each grid point back as an exact float: the count times the step is exact,
// and so is its sum with the center.
// The grids of two meshes have common points: each point of the coarser grid is a point of the finer one. So two
// meshes that share a vertex whose coordinates are on the coarser grid of the two draw it at the same place, bit for
// bit, and no pixel between them is left open. With the bounds of each mesh as the range of its 16 bits
// (meshopt_quantizeUnorm on its own), two terrain tiles put a vertex of their common border up to a
// millimetre apart, and the sky showed through as a line. This grid is Magic's own, with no source.
// Center: The middle of the mesh's box, moved to the nearest grid point.
// HalfExtents: The half extents of the box about Center, which holds the mesh.
// Steps: The metres of a step along each axis.
// Exponents: The power of two of each step plus ExponentBias, a byte for each axis from
// the low byte up: what the mesh's row gives the shader.
internal readonly record struct PositionPacking(Vector3 Center, Vector3 HalfExtents, Vector3 Steps, uint Exponents)
{
    // The count that packs the center: the middle of 16 bits.
    private const int CenterCount = 32768;

    // What Exponents adds to a power of two, so that it is a byte.
    private const int ExponentBias = 128;

    // The most steps from the center to a face of the box before the center moves to a grid point. The move is at
    // most half a step, so a position stays within 32767 steps of the center.
    private const float StepsToFace = 32766;

    // The bits of a float's fraction less one: a coordinate of that many steps and each smaller one is a float.
    private const int ExactBits = 22;

    private const int LeastExponent = -100;

    // The grid of a mesh whose box has the center center and the half extents
    // halfExtents.
    public static PositionPacking Fit(Vector3 center, Vector3 halfExtents)
    {
        (float centerX, float halfX, float stepX, uint exponentX) = FitAxis(center.X, halfExtents.X);
        (float centerY, float halfY, float stepY, uint exponentY) = FitAxis(center.Y, halfExtents.Y);
        (float centerZ, float halfZ, float stepZ, uint exponentZ) = FitAxis(center.Z, halfExtents.Z);

        return new PositionPacking(
            new Vector3(centerX, centerY, centerZ),
            new Vector3(halfX, halfY, halfZ),
            new Vector3(stepX, stepY, stepZ),
            exponentX | (exponentY << 8) | (exponentZ << 16)
        );
    }

    // The count of steps of value from center, plus
    // CenterCount, in 16 bits.
    public static uint GetCount(float value, float center, float step) =>
        (uint)Math.Clamp((int)MathF.Round((value - center) / step) + CenterCount, 0, ushort.MaxValue);

    // The step along an axis of the grid of a mesh that reaches half from its center and whose
    // farthest coordinate is reach from the origin.
    // A mesh with a smaller half extent and a smaller reach never has a coarser step.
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
        // a wider box never has a finer step, which the Landscape gem needs for the borders of its tiles.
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
