namespace Magic.Utils;

internal static class SpanHash
{
    /// <summary>
    /// Computes one hash code from each of <paramref name="values"/>, in order.
    /// </summary>
    public static int Compute<T>(ReadOnlySpan<T> values)
    {
        HashCode hash = default;
        foreach (T value in values)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }
}
