using System.Numerics;

namespace Magic.Samples.Tests;

/// <summary>
/// Compares places and directions that floats calculate.
/// </summary>
internal static class Near
{
    /// <summary>
    /// Whether the two are less than a tenth of a millimetre apart.
    /// </summary>
    public static bool Compare(Vector3 expected, Vector3 actual) => Vector3.Distance(expected, actual) < 0.0001f;
}
