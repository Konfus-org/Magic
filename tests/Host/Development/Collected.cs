namespace Magic.Host.Tests.Development;

/// <summary>
/// Whether the garbage collector takes the code that a run unloaded.
/// </summary>
internal static class Collected
{
    /// <summary>
    /// Collects until <paramref name="code"/> is gone, and gives false when something still holds it.
    /// </summary>
    /// <remarks>
    /// The runtime unloads code after its finalizers ran, which takes more than one collection.
    /// </remarks>
    public static bool IsGone(WeakReference code)
    {
        for (int collection = 0; collection < 20 && code.IsAlive; collection++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        return !code.IsAlive;
    }
}
