namespace Magic.Development;

/// <summary>
/// The names that the native libraries of this system have on the disk: the identifier of its runtime, as
/// <c>linux-x64</c>, which names their folder, and the extension of a library file, as <c>.so</c>.
/// </summary>
internal readonly record struct NativePlatform(string RuntimeIdentifier, string LibraryExtension);
