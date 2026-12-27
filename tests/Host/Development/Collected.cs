namespace Magic.Host.Tests.Development;

/// <summary>
/// Whether the garbage collector takes the code that a run unloaded.
/// </summary>
internal static class Collected
{
    // One collection takes code that nothing holds. The runtime promises no count, so the limit is far above that, and
    // only code that something holds reaches it.
    private const int CollectionLimit = 200;

    /// <summary>
    /// Collects until <paramref name="code"/> is gone, and gives false when something still holds it.
    /// </summary>
    /// <remarks>
    /// Make <paramref name="code"/> in a method that is not inlined, so that no local of the test holds the code. The
    /// runtime unloads code after its finalizers ran, so each collection waits for them.
    /// </remarks>
    public static bool IsGone(WeakReference code)
    {
        for (int collection = 0; collection < CollectionLimit && code.IsAlive; collection++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        return !code.IsAlive;
    }
}
