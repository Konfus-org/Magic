using System.Linq;
using Magic.Graphics.Api;
using Xunit;

namespace Magic.Tests.Graphics.Api;

/// <summary>
/// The passes of a frame in batches, between which the provider waits.
/// </summary>
public sealed class GpuCommandsTests
{
    [Theory]
    [InlineData(0, "A B")]
    [InlineData(1, "C")]
    [InlineData(2, "D E")]
    public void ABatchHoldsThePassesUpToTheNextBatch(int batch, string names)
    {
        GpuPass[] passes = [.. "ABCDE".Select(static name => new GpuPass { Name = name.ToString() })];
        int[] starts = [0, 2, 3];
        GpuCommands commands = new(passes, starts);

        ReadOnlySpan<GpuPass> held = commands.GetBatch(batch);

        Assert.Equal(names, string.Join(' ', held.ToArray().Select(static pass => pass.Name)));
    }
}
