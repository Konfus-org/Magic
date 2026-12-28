using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace Magic.ImGuiDebugUI.Tests;

/// <summary>
/// The text of a frame as C strings, whose pointers stay good to the end of the frame.
/// </summary>
public sealed unsafe class TextArenaTests
{
    // More characters than a block of the arena has room for.
    private const int MoreThanABlock = 100_000;

    [Fact]
    public void ATextIsUtf8ThatEndsInNul()
    {
        using TextArena arena = new();

        byte* text = arena.Add("Größe", "##1");

        Assert.Equal("Größe##1", Read(text));
    }

    [Fact]
    public void AnEmptyTextAfterAnotherIsEmpty()
    {
        using TextArena arena = new();
        arena.Add("Speed");

        byte* text = arena.Add(string.Empty);

        Assert.Equal(string.Empty, Read(text));
    }

    [Fact]
    public void ATextStaysGoodWhenTheNextOnesNeedAnotherBlock()
    {
        using TextArena arena = new();
        byte* first = arena.Add("Speed");

        arena.Add(new string('a', MoreThanABlock));

        Assert.Equal("Speed", Read(first));
    }

    [Fact]
    public void ATextLargerThanABlockIsWhole()
    {
        using TextArena arena = new();
        string large = new('a', MoreThanABlock);

        byte* text = arena.Add(large);

        Assert.Equal(large, Read(text));
    }

    [Fact]
    public void ALargerTextThanTheBlockOfTheFrameBeforeIsWhole()
    {
        using TextArena arena = new();
        arena.Add("Speed");
        arena.Reset();
        string large = new('a', MoreThanABlock);

        byte* text = arena.Add(large);

        Assert.Equal(large, Read(text));
    }

    [Fact]
    public void AResetUsesTheSameMemoryAgain()
    {
        using TextArena arena = new();
        byte* before = arena.Add("Speed");
        arena.Reset();

        byte* after = arena.Add("Light");

        Assert.Equal((nint)before, (nint)after);
    }

    private static string Read(byte* text) =>
        Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text));
}
