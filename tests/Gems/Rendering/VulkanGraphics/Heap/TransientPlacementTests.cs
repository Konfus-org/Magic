using System.Linq;
using Magic.Graphics.Api;
using Magic.VulkanGraphics.Frames;
using Magic.VulkanGraphics.Heap;
using Vortice.Vulkan;
using Xunit;

namespace Magic.VulkanGraphics.Tests.Heap;

/// <summary>
/// The placement of the transient textures: how long each one lives in a frame, and where it goes in the block of
/// memory that they share.
/// </summary>
public sealed class TransientPlacementTests
{
    private const uint TextureId = 5;

    [Fact]
    public void TwoTexturesThatLiveAtTheSameTimeShareNoMemory()
    {
        Transient first = Create(1, bytes: 100, from: 0, to: 2);
        Transient second = Create(2, bytes: 50, from: 2, to: 3);

        (ulong bytes, _) = TransientPlacement.Place([first, second]);

        Assert.Equal((0ul, 100ul, 150ul), (first.Offset, second.Offset, bytes));
    }

    [Fact]
    public void TwoTexturesThatLiveOneAfterTheOtherShareTheirMemory()
    {
        Transient first = Create(1, bytes: 100, from: 0, to: 1);
        Transient second = Create(2, bytes: 50, from: 2, to: 3);

        (ulong bytes, _) = TransientPlacement.Place([first, second]);

        Assert.Equal((0ul, 0ul, 100ul), (first.Offset, second.Offset, bytes));
    }

    [Fact]
    public void TheLongestLifetimeIsPlacedFirst()
    {
        Transient big = Create(1, bytes: 100, from: 0, to: 1);
        Transient longest = Create(2, bytes: 10, from: 0, to: 5);

        TransientPlacement.Place([big, longest]);

        Assert.Equal((10ul, 0ul), (big.Offset, longest.Offset));
    }

    [Fact]
    public void OfTwoEqualLifetimesTheBiggestIsPlacedFirst()
    {
        Transient small = Create(1, bytes: 10, from: 0, to: 1);
        Transient big = Create(2, bytes: 100, from: 0, to: 1);

        TransientPlacement.Place([small, big]);

        Assert.Equal((100ul, 0ul), (small.Offset, big.Offset));
    }

    [Fact]
    public void OfTwoEqualTexturesTheOldestIsPlacedFirst()
    {
        Transient newer = Create(2, bytes: 10, from: 0, to: 1);
        Transient older = Create(1, bytes: 10, from: 0, to: 1);

        TransientPlacement.Place([newer, older]);

        Assert.Equal((10ul, 0ul), (newer.Offset, older.Offset));
    }

    [Fact]
    public void AnOffsetIsAMultipleOfTheAlignment()
    {
        Transient first = Create(1, bytes: 100, from: 0, to: 2);
        Transient second = Create(2, bytes: 50, from: 0, to: 1, alignment: 64);

        TransientPlacement.Place([first, second]);

        Assert.Equal(128ul, second.Offset);
    }

    [Fact]
    public void ATextureGoesIntoTheLowestGapThatHoldsIt()
    {
        // The first and the third live all the time. The second, between them, is gone before the last begins.
        Transient low = Create(1, bytes: 100, from: 0, to: 9);
        Transient gone = Create(2, bytes: 80, from: 0, to: 8);
        Transient high = Create(3, bytes: 60, from: 2, to: 9);
        Transient last = Create(4, bytes: 80, from: 9, to: 9);

        TransientPlacement.Place([low, gone, high, last]);

        Assert.Equal((180ul, 100ul), (high.Offset, last.Offset));
    }

    [Fact]
    public void ATextureThatIsTooBigForAGapGoesPastIt()
    {
        Transient low = Create(1, bytes: 100, from: 0, to: 9);
        Transient gone = Create(2, bytes: 80, from: 0, to: 8);
        Transient high = Create(3, bytes: 60, from: 2, to: 9);
        Transient last = Create(4, bytes: 81, from: 9, to: 9);

        TransientPlacement.Place([low, gone, high, last]);

        Assert.Equal(240ul, last.Offset);
    }

    [Theory]
    [InlineData(0b0110, 0b0011, 0b0010)]
    [InlineData(0b0100, 0b0011, 0)]
    public void TheMemoryIsOfATypeThatSuitsEachTexture(uint first, uint second, uint suited)
    {
        List<Transient> placed =
        [
            Create(1, bytes: 1, from: 0, to: 0, types: first),
            Create(2, bytes: 1, from: 0, to: 0, types: second),
        ];

        (_, uint types) = TransientPlacement.Place(placed);

        Assert.Equal(suited, types);
    }

    [Fact]
    public void ATextureLivesFromItsFirstBatchToItsLast()
    {
        Transient texture = CreateUnused();

        bool isGrown = FindLifetimes(
            texture,
            [CreatePass(), CreatePass(GpuAccess.ShaderWrite), CreatePass(), CreatePass(GpuAccess.ShaderRead)]
        );

        Assert.Equal((true, 1, 3), (isGrown, texture.HeldFirst, texture.HeldLast));
    }

    [Fact]
    public void TheSameFrameAgainDoesNotGrowALifetime()
    {
        Transient texture = CreateUnused();
        GpuPass[] passes = [CreatePass(GpuAccess.ShaderWrite), CreatePass(GpuAccess.ShaderRead)];
        FindLifetimes(texture, passes);

        bool isGrown = FindLifetimes(texture, passes);

        Assert.False(isGrown);
    }

    [Fact]
    public void ALifetimeDoesNotShrinkInAFrameOfFewerUses()
    {
        Transient texture = CreateUnused();
        FindLifetimes(texture, [CreatePass(GpuAccess.ShaderWrite), CreatePass(), CreatePass(GpuAccess.ShaderRead)]);

        FindLifetimes(texture, [CreatePass(), CreatePass(GpuAccess.ShaderWrite)]);

        Assert.Equal((0, 2), (texture.HeldFirst, texture.HeldLast));
    }

    [Fact]
    public void APassThatIsLeftOutUsesNoTexture()
    {
        Transient texture = CreateUnused();

        FindLifetimes(
            texture,
            [CreatePass(GpuAccess.ShaderWrite), CreatePass(GpuAccess.ShaderRead)],
            Recording.Recorded,
            Recording.LeftOut
        );

        Assert.Equal(0, texture.HeldLast);
    }

    [Theory]
    [InlineData(GpuAccess.ColorTarget, 1)]
    [InlineData(GpuAccess.DepthTarget, 1)]
    [InlineData(GpuAccess.ShaderRead, 0)]
    public void APassThatOnlyClearsUsesItsTargets(GpuAccess access, int last)
    {
        Transient texture = CreateUnused();

        FindLifetimes(
            texture,
            [CreatePass(GpuAccess.ShaderWrite), CreatePass(access)],
            Recording.Recorded,
            Recording.ClearsOnly
        );

        Assert.Equal(last, texture.HeldLast);
    }

    [Fact]
    public void ATextureThatNoPassUsesLivesInTheFirstBatch()
    {
        Transient texture = CreateUnused();

        FindLifetimes(texture, [CreatePass(), CreatePass()]);

        Assert.Equal((0, 0), (texture.HeldFirst, texture.HeldLast));
    }

    [Fact]
    public void TheLastUseIsThatOfTheLastBatchAlone()
    {
        Transient texture = CreateUnused();

        FindLifetimes(texture, [CreatePass(GpuAccess.ColorTarget), CreatePass(GpuAccess.CopySource)]);

        Assert.Equal((VkPipelineStageFlags2.AllTransfer, VkAccessFlags2.TransferRead), texture.LastUse);
    }

    [Fact]
    public void TheUsesOfTheLastBatchAddUp()
    {
        Transient texture = CreateUnused();
        GpuPass[] passes = [CreatePass(GpuAccess.CopySource), CreatePass(GpuAccess.HostRead)];
        int[] batchStarts = [0];

        TransientPlacement.FindLifetimes(
            new GpuCommands(passes, batchStarts),
            [Recording.Recorded, Recording.Recorded],
            [texture],
            new() { [TextureId] = texture }
        );

        Assert.Equal(
            (
                VkPipelineStageFlags2.AllTransfer | VkPipelineStageFlags2.Host,
                VkAccessFlags2.TransferRead | VkAccessFlags2.HostRead
            ),
            texture.LastUse
        );
    }

    [Fact]
    public void ATextureWaitsForThoseBeforeItInItsMemory()
    {
        Transient left = CreateUsed(1, offset: 0, to: 0, VkPipelineStageFlags2.Host, VkAccessFlags2.HostRead);
        Transient right = CreateUsed(2, offset: 90, to: 1, VkPipelineStageFlags2.Copy, VkAccessFlags2.TransferRead);
        Transient texture = Create(3, bytes: 100, from: 2, to: 3);

        (VkPipelineStageFlags2 stages, VkAccessFlags2 access) = TransientPlacement.FindAliasWait(
            texture,
            [left, right, texture]
        );

        Assert.Equal(VkAccessFlags2.HostRead | VkAccessFlags2.TransferRead, access);
        Assert.Equal(VkPipelineStageFlags2.TopOfPipe | VkPipelineStageFlags2.Host | VkPipelineStageFlags2.Copy, stages);
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(0, 2)]
    public void ATextureDoesNotWaitForOneInOtherMemoryOrAtTheSameTime(ulong offset, int to)
    {
        Transient other = CreateUsed(1, offset, to, VkPipelineStageFlags2.Host, VkAccessFlags2.HostRead);
        Transient texture = Create(2, bytes: 100, from: 2, to: 3);

        (_, VkAccessFlags2 access) = TransientPlacement.FindAliasWait(texture, [other, texture]);

        Assert.Equal(VkAccessFlags2.None, access);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(64, 64)]
    [InlineData(65, 128)]
    public void AValueGoesUpToTheNextMultipleOfTheAlignment(ulong value, ulong aligned)
    {
        ulong up = TransientPlacement.AlignUp(value, 64);

        Assert.Equal(aligned, up);
    }

    // Finds the lifetime of the texture in a frame with a batch for each pass. The passes run whole when the test gives
    // no recordings.
    private static bool FindLifetimes(Transient texture, GpuPass[] passes, params Recording[] recordings) =>
        TransientPlacement.FindLifetimes(
            new GpuCommands(passes, Enumerable.Range(0, passes.Length).ToArray()),
            recordings.Length > 0 ? recordings : new Recording[passes.Length],
            [texture],
            new() { [TextureId] = texture }
        );

    // A pass that uses the texture, or none when the test gives no access.
    private static GpuPass CreatePass(GpuAccess access = GpuAccess.None) =>
        new()
        {
            Name = "Pass",
            Uses =
                access == GpuAccess.None
                    ? ReadOnlyMemory<GpuUse>.Empty
                    : new GpuUse[]
                    {
                        new()
                        {
                            Id = TextureId,
                            IsTexture = true,
                            Access = access,
                        },
                    },
        };

    private static Transient CreateUnused() =>
        new(new TextureDescription(new ResourceHandle<GpuTexture>("Color"), 8, 8, GpuFormat.R8Unorm), 1);

    private static Transient Create(
        int number,
        ulong bytes,
        int from,
        int to,
        ulong alignment = 1,
        uint types = uint.MaxValue
    ) =>
        new(new TextureDescription(new ResourceHandle<GpuTexture>("Color"), 8, 8, GpuFormat.R8Unorm), number)
        {
            Requirements = new VkMemoryRequirements
            {
                size = bytes,
                alignment = alignment,
                memoryTypeBits = types,
            },
            HeldFirst = from,
            HeldLast = to,
        };

    // A texture of 20 bytes at the offset, from the first batch to the batch of its last use.
    private static Transient CreateUsed(
        int number,
        ulong offset,
        int to,
        VkPipelineStageFlags2 stages,
        VkAccessFlags2 access
    )
    {
        Transient used = Create(number, bytes: 20, from: 0, to);
        used.Offset = offset;
        used.LastUse = (stages, access);

        return used;
    }
}
