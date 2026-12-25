using System.Collections.Concurrent;

namespace Magic.Development;

/// <summary>
/// The native libraries that the code of the gems loaded, one time for each name in the process.
/// </summary>
/// <remarks>
/// The host makes it one time and gives it to each run, because no library is ever freed. Two copies of a library
/// would each keep their own state, such as a window. Any thread.
/// </remarks>
internal sealed class NativeLibraries
{
    // The Lazy of a name loads it one time, also when two gems ask for it at the same time.
    private readonly ConcurrentDictionary<string, Lazy<nint>> _loaded = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the library named <paramref name="name"/>, which <paramref name="load"/> loads from the path that
    /// <paramref name="findPath"/> gives when no code loaded it before.
    /// </summary>
    /// <returns>0 when it is not loaded and has no path.</returns>
    public nint GetOrLoad(string name, Func<string, string?> findPath, Func<string, string, nint> load)
    {
        if (!_loaded.TryGetValue(name, out Lazy<nint>? library))
        {
            // Nothing is kept for a name that this code does not carry, as the code of another gem can carry it.
            if (findPath(name) is not { } path)
                return 0;

            library = _loaded.GetOrAdd(name, _ => new Lazy<nint>(() => load(name, path)));
        }

        try
        {
            return library.Value;
        }
        catch
        {
            // A Lazy keeps what it threw. Without it, the next call tries again.
            _loaded.TryRemove(KeyValuePair.Create(name, library));

            throw;
        }
    }
}
