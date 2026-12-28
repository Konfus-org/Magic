using Magic.Testing;
using Magic.Threading;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Tests.Threading;

/// <summary>
/// Work that nothing waits for.
/// </summary>
public sealed class TaskExtensionsTests
{
    [Fact]
    public void WorkThatFailsIsLoggedWithItsCause()
    {
        using TestRun run = new();
        Task failed = Task.FromException(new InvalidOperationException("no ink"));

        failed.FireAndForget(run.Get<Log>());
        run.UpdateUntil(() => run.Logged.Errors.Count > 0);

        Assert.Contains("no ink", Assert.Single(run.Logged.Errors), StringComparison.Ordinal);
    }
}
