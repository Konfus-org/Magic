using Magic.Graphics.Worlds;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.Graphics.Worlds;

/// <summary>
/// The moves in the world that a gem takes to know what it must draw again.
/// </summary>
public sealed class GpuWorldTests
{
    [Fact]
    public void AMoveIsTakenWithItsPlace()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld() with { MovedVersion = 5 };
        uint seen = 4;

        bool hasMoved = world.TakeMoves(ref seen, out bool isPlaceKnown);

        Assert.Equal((true, true, 5u), (hasMoved, isPlaceKnown, seen));
    }

    [Fact]
    public void AMoveIsTakenOneTime()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld() with { MovedVersion = 5 };
        uint seen = 4;
        world.TakeMoves(ref seen, out _);

        bool hasMoved = world.TakeMoves(ref seen, out _);

        Assert.False(hasMoved);
    }

    [Fact]
    public void ThePlaceOfMovesThatWereMissedIsNotKnown()
    {
        using RenderTestRun run = new();
        GpuWorld world = run.CreateWorld() with { MovedVersion = 5 };
        uint seen = 3;

        bool hasMoved = world.TakeMoves(ref seen, out bool isPlaceKnown);

        Assert.Equal((true, false), (hasMoved, isPlaceKnown));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void OnlyAMeshThatIsListedWaitsForItsOcclusion(int mesh, bool isPending)
    {
        using RenderTestRun run = new();
        GpuWorld world = RenderTestRun.SetPendingOcclusion(run.CreateWorld(), false, true);

        bool isWaiting = world.IsOcclusionPending(mesh);

        Assert.Equal(isPending, isWaiting);
    }
}
