namespace Magic.Utils;

internal static class SpanHash
{
    // HashCode adds one value at a time, so a list of values needs this loop.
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
