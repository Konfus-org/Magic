using Xunit;

namespace Magic.SlangShaderCompiler.Tests;

/// <summary>
/// How many compilers run at the same time.
/// </summary>
public sealed class SlangWorkersTests
{
    [Theory]
    [InlineData(16, 4, 4)]
    [InlineData(4, 8, 2)]
    [InlineData(1, 8, 1)]
    [InlineData(16, 0, 1)]
    public void TheWorkersTakeHalfTheThreadsUpToTheLimit(int processorCount, int maxWorkers, int workers)
    {
        int count = SlangWorkers.GetWorkerCount(processorCount, maxWorkers);

        Assert.Equal(workers, count);
    }
}
