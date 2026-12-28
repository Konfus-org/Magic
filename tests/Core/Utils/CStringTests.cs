using Magic.Utils;
using Xunit;

namespace Magic.Tests.Utils;

/// <summary>
/// The text that a native library takes and gives.
/// </summary>
public sealed class CStringTests
{
    [Fact]
    public void ToBytesEndsTheTextWithAZero()
    {
        byte[] bytes = CString.ToBytes("é");

        Assert.Equal([0xC3, 0xA9, 0], bytes);
    }

    [Fact]
    public unsafe void ReadStopsAtTheZero()
    {
        string text;
        fixed (byte* bytes = "one\0two\0"u8)
        {
            text = CString.Read(bytes);
        }

        Assert.Equal("one", text);
    }

    [Fact]
    public unsafe void ReadOfNoTextGivesTheEmptyText()
    {
        string text = CString.Read(null);

        Assert.Empty(text);
    }
}
